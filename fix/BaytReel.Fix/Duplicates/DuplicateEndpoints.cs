using System.Text.Json;
using BaytReel.Core.Audit;
using BaytReel.Core.Checks;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Listings;
using BaytReel.Core.Products;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Web;
using BaytReel.Fix.Data;
using BaytReel.Fix.Proposals;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Fix.Duplicates;

/// <summary>One listing of a group, with what a reviewer compares.</summary>
public sealed record DuplicateListing(
    Guid Id,
    Guid FindingId,
    string? Ref,
    string? Title,
    string? Description,
    long? PriceAmount,
    string? PriceCurrency,
    PricePeriod? PricePeriod,
    string? Location,
    string? Category,
    Dictionary<string, JsonElement> Attributes,
    IReadOnlyList<string> PhotoUrls,
    string? Link,
    DateTimeOffset FirstSeenAt,
    DateTimeOffset LastSeenAt);

/// <summary>
/// A near-duplicate group. Open: nobody has decided. Kept / NotDuplicates: decided, with
/// <c>KeptListingId</c> for the first; <c>Exported</c> once a removal went to the agency.
/// </summary>
public sealed record DuplicateGroupResponse(
    string Key,
    IReadOnlyList<string> Reasons,
    string Status,
    Guid? KeptListingId,
    bool Exported,
    IReadOnlyList<DuplicateListing> Listings,
    IReadOnlyList<Guid>? AllowedKeepIds = null,
    int? ReviewedCount = null,
    int? ApprovedCount = null);

/// <summary>"keep" (with <c>Keep</c>, the listing to keep) or "not_duplicates".</summary>
public sealed record DuplicateDecisionRequest(string? Action, Guid? Keep);

/// <summary>
/// Near-duplicate review (architecture §5): the groups the near-duplicate check found, and per group
/// "keep this one" (the others get an approved proposal to remove them, which the export hands the
/// agency) or "not duplicates" (every finding rejected, never raised again for that group). Nothing
/// on a listing changes here. Everyone in the agency decides; every decision is audited.
/// </summary>
public static class DuplicateEndpoints
{
    public const string Open = "open";
    public const string Kept = "kept";
    public const string NotDuplicates = "not_duplicates";

    /// <summary>The proposal for a listing to take down: field <c>status</c>, new value <c>removed</c>.</summary>
    public const string StatusField = "status";
    public const string Removed = "removed";

    public static IEndpointRouteBuilder MapDuplicateEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/fix/duplicates").WithTags("Fix").RequireAgency().RequireProduct(Product.Fix);
        group.MapGet("", List).WithName("FixDuplicates");
        group.MapGet("/{key}", Get).WithName("FixDuplicateGroup");
        group.MapPost("/{key}/decision", Decide).RequireAgency(MemberRole.Staff).WithName("FixDecideDuplicates");
        group.MapDelete("/{key}/decision", Undo).RequireAgency(MemberRole.Staff).WithName("FixUndoDuplicates");
        return app;
    }

    /// <summary>Groups still waiting for a decision, largest first.</summary>
    private static async Task<Ok<List<DuplicateGroupResponse>>> List(CoreDbContext core, FixDbContext fix, CancellationToken cancellationToken)
    {
        var findings = await core.Findings.AsNoTracking()
            .Where(f => f.CheckCode == NearDuplicateRule.RuleCode)
            .ToListAsync(cancellationToken);
        // Include the already-reviewed members of a partially reviewed group, not just its open rows.
        var pending = CurrentFindings(findings).GroupBy(f => f.Params.GetValueOrDefault("group"))
            .Where(g => g.Any(f => f.Status == FindingStatus.Open)).SelectMany(g => g).ToList();
        var groups = await ResponsesAsync(core, fix, pending, cancellationToken);
        return TypedResults.Ok(groups.OrderByDescending(g => g.Listings.Count).ThenBy(g => g.Listings[0].Ref, StringComparer.Ordinal).ToList());
    }

    private static async Task<Results<Ok<DuplicateGroupResponse>, ProblemHttpResult>> Get(
        string key, CoreDbContext core, FixDbContext fix, CancellationToken cancellationToken)
    {
        var findings = await GroupFindingsAsync(core.Findings.AsNoTracking(), key, cancellationToken);
        var group = (await ResponsesAsync(core, fix, findings, cancellationToken)).SingleOrDefault();
        return group is null ? Problems.NotFound() : TypedResults.Ok(group);
    }

    private static async Task<Results<Ok<DuplicateGroupResponse>, ValidationProblem, ProblemHttpResult>> Decide(
        string key,
        DuplicateDecisionRequest request,
        CoreDbContext core,
        FixDbContext fix,
        ITenantContext tenant,
        AuditLog audit,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var action = request.Action?.Trim().ToLowerInvariant();
        if (action is not ("keep" or NotDuplicates))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["action"] = [action is null ? ValidationCodes.Required : ValidationCodes.Unsupported],
            });
        }

        await using var transaction = await core.BeginSharedTransactionAsync(fix, cancellationToken);
        var findings = await GroupFindingsAsync(core.Findings, key, cancellationToken);
        if (findings.Count == 0)
        {
            return Problems.NotFound();
        }

        if (findings.All(f => f.Status == FindingStatus.Resolved))
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, FixErrorCodes.FindingClosed, "A later sync no longer finds these duplicates.");
        }

        findings = findings.Where(f => f.Status != FindingStatus.Resolved).ToList();
        if (findings.Count < 2)
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, FixErrorCodes.FindingClosed, "A later sync no longer finds these duplicates.");
        }

        if (action == "keep" && (request.Keep is not { } keepId || findings.All(f => f.ListingId != keepId)))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["keep"] = [request.Keep is null ? ValidationCodes.Required : ValidationCodes.Unsupported],
            });
        }

        var ids = findings.Select(f => f.Id).ToList();
        var existing = await fix.Proposals.Where(p => ids.Contains(p.FindingId)).ToListAsync(cancellationToken);
        var exported = existing.Where(p => p.ExportId is not null).ToList();
        var open = findings.Where(f => f.Status == FindingStatus.Open).ToList();
        var partial = open.Count > 0;
        var reviewedCount = open.Count;
        var approvedCount = action == "keep" ? open.Count(f => f.ListingId != request.Keep
            && !exported.Any(p => p.FindingId == f.Id && IsRemoval(p))) : 0;
        if (exported.Count > 0 && !partial)
        {
            return FixErrorCodes.Exported();
        }

        var now = time.GetUtcNow();
        var listingIds = findings.Select(f => f.ListingId).ToList();
        var refs = await core.Listings.AsNoTracking().Where(l => listingIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, l => l.Ref, cancellationToken);
        // An actual exported removal is final. An older individual approval with no field/value
        // was not a removal; retain that history and record the new group decision separately.
        var removals = exported.Where(IsRemoval).ToList();
        if (exported.Any(p => !IsRemoval(p) && (p.Field is not null || p.NewValue is not null))
            || (removals.Count > 0 && (action != "keep" || !AllowedKeepIds(existing, refs).Contains(request.Keep!.Value))))
        {
            return FixErrorCodes.Exported();
        }

        var locked = exported.ToDictionary(p => p.FindingId);
        fix.Proposals.RemoveRange(existing.Where(p => p.ExportId is null));
        for (var i = 0; i < findings.Count; i++)
        {
            var finding = findings[i];
            if (locked.TryGetValue(finding.Id, out var previous))
            {
                if (finding.Status == FindingStatus.Open)
                {
                    finding.Status = FindingStatus.Accepted;
                    finding.ClosedAt = previous.DecidedAt;
                }

                if (IsRemoval(previous))
                {
                    continue; // Never replace an exported take-down.
                }

                // Keep the previous exported finding/proposal intact. A new finding with the same
                // fingerprint represents this explicit group review, and will not reappear on sync.
                var next = new Finding
                {
                    Id = Guid.CreateVersion7(now),
                    AgencyId = finding.AgencyId,
                    ListingId = finding.ListingId,
                    CheckCode = finding.CheckCode,
                    CheckVersion = finding.CheckVersion,
                    Kind = finding.Kind,
                    Severity = finding.Severity,
                    Source = finding.Source,
                    Field = finding.Field,
                    CurrentValue = finding.CurrentValue,
                    SuggestedValue = finding.SuggestedValue,
                    Params = new(finding.Params),
                    Evidence = new(finding.Evidence),
                    Confidence = finding.Confidence,
                    Fingerprint = finding.Fingerprint,
                    CreatedAt = now > finding.CreatedAt.AddTicks(10) ? now : finding.CreatedAt.AddTicks(10),
                };
                core.Findings.Add(next);
                findings[i] = finding = next;
            }

            var remove = action == "keep" && finding.ListingId != request.Keep;
            fix.Proposals.Add(new Proposal
            {
                Id = Guid.CreateVersion7(now),
                FindingId = finding.Id,
                ListingId = finding.ListingId,
                Field = remove ? StatusField : null,
                OldValue = null,
                NewValue = remove ? Removed : null,
                Status = remove ? ProposalStatus.Approved : ProposalStatus.Rejected,
                // For a removal, the REF of the listing kept instead, which the export shows as "duplicate of".
                Reason = remove ? refs.GetValueOrDefault(request.Keep!.Value) : action == "keep" ? Kept : NotDuplicates,
                DecidedByUserId = tenant.UserId!.Value,
                DecidedAt = now,
            });
            finding.Status = remove ? FindingStatus.Accepted : FindingStatus.Rejected;
            finding.ClosedAt = now;
        }

        audit.Record(core, action == "keep" ? "fix.duplicates_kept" : "fix.duplicates_rejected", "duplicate_group", key,
            after: new { Kept = action == "keep" ? request.Keep : null, Listings = listingIds });
        await fix.SaveChangesAsync(cancellationToken);
        await core.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        var group = (await ResponsesAsync(core, fix, findings, cancellationToken)).Single();
        return TypedResults.Ok(group with { ReviewedCount = reviewedCount, ApprovedCount = approvedCount });
    }

    /// <summary>Takes a group decision back: its findings open again. Not once a removal went out in an export.</summary>
    internal static async Task<Results<NoContent, ProblemHttpResult>> Undo(
        string key, CoreDbContext core, FixDbContext fix, AuditLog audit, CancellationToken cancellationToken)
    {
        await using var transaction = await core.BeginSharedTransactionAsync(fix, cancellationToken);
        var findings = await GroupFindingsAsync(core.Findings, key, cancellationToken);
        var ids = findings.Select(f => f.Id).ToList();
        var proposals = await fix.Proposals.Where(p => ids.Contains(p.FindingId)).ToListAsync(cancellationToken);
        if (proposals.Count == 0)
        {
            return Problems.NotFound();
        }

        if (proposals.Any(p => p.ExportId is not null))
        {
            return FixErrorCodes.Exported();
        }

        foreach (var finding in findings.Where(f => f.Status is FindingStatus.Accepted or FindingStatus.Rejected))
        {
            finding.Status = FindingStatus.Open;
            finding.ClosedAt = null;
        }

        fix.Proposals.RemoveRange(proposals);
        audit.Record(core, "fix.duplicates_undone", "duplicate_group", key, after: new { Count = proposals.Count });
        await fix.SaveChangesAsync(cancellationToken);
        await core.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return TypedResults.NoContent();
    }

    /// <summary>The group's findings; the key is in each finding's params.</summary>
    private static async Task<List<Finding>> GroupFindingsAsync(IQueryable<Finding> findings, string key, CancellationToken cancellationToken)
    {
        var all = await findings.Where(f => f.CheckCode == NearDuplicateRule.RuleCode).ToListAsync(cancellationToken);
        return CurrentFindings(all.Where(f => f.Params.GetValueOrDefault("group") == key));
    }

    // A fresh group review may follow a legacy, individually exported no-op. Show one current
    // finding per member, while retaining the earlier finding and its export for audit/history.
    private static List<Finding> CurrentFindings(IEnumerable<Finding> findings) =>
        findings.GroupBy(f => (f.Params.GetValueOrDefault("group"), f.ListingId))
            .Select(g => g.OrderByDescending(f => f.Status != FindingStatus.Resolved)
                .ThenByDescending(f => f.CreatedAt).ThenByDescending(f => f.Id).First()).ToList();

    private static bool IsRemoval(Proposal p) => p.Field == StatusField && p.NewValue == Removed
        && p.Status != ProposalStatus.Rejected;

    // An exported removal cannot be reversed. Preserve the prior kept listing if known; otherwise
    // only allow a listing that has not itself been exported for removal.
    private static List<Guid> AllowedKeepIds(IReadOnlyList<Proposal> proposals, IReadOnlyDictionary<Guid, string?> refs)
    {
        var removals = proposals.Where(p => p.ExportId is not null && IsRemoval(p)).ToList();
        var kept = proposals.FirstOrDefault(p => p.Status == ProposalStatus.Rejected && p.Reason == Kept)?.ListingId;
        var remaining = refs.Where(r => !removals.Any(p => p.ListingId == r.Key)).ToList();
        if (kept is not null)
        {
            return remaining.Where(r => r.Key == kept).Select(r => r.Key).ToList();
        }

        // REFs can change on sync. When only one member was not removed, the identity is
        // unambiguous even if its REF changed. Otherwise use the reference recorded in the export.
        if (remaining.Count == 1)
        {
            return [remaining[0].Key];
        }

        return remaining.Where(r => removals.All(p => string.IsNullOrEmpty(p.Reason) || p.Reason == r.Value))
            .Select(r => r.Key).ToList();
    }

    private static async Task<List<DuplicateGroupResponse>> ResponsesAsync(
        CoreDbContext core, FixDbContext fix, List<Finding> findings, CancellationToken cancellationToken)
    {
        if (findings.Count == 0)
        {
            return [];
        }

        var listingIds = findings.Select(f => f.ListingId).Distinct().ToList();
        var findingIds = findings.Select(f => f.Id).ToList();
        var listings = await core.Listings.AsNoTracking().AsSplitQuery().Include(l => l.Photos)
            .Where(l => listingIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, cancellationToken);
        var links = (await core.SourceListings.AsNoTracking()
                .Where(s => listingIds.Contains(s.ListingId) && s.SourceUrl != null)
                .OrderBy(s => s.FirstSeenAt)
                .Select(s => new { s.ListingId, s.SourceUrl })
                .ToListAsync(cancellationToken))
            .GroupBy(s => s.ListingId).ToDictionary(g => g.Key, g => g.First().SourceUrl);
        var proposals = await fix.Proposals.AsNoTracking().Where(p => findingIds.Contains(p.FindingId))
            .ToDictionaryAsync(p => p.FindingId, cancellationToken);

        var result = new List<DuplicateGroupResponse>();
        foreach (var group in findings.GroupBy(f => f.Params.GetValueOrDefault("group") ?? ""))
        {
            var members = group.Where(f => listings.ContainsKey(f.ListingId)).ToList();
            if (members.Count < 2)
            {
                continue;
            }

            var decided = members.Select(f => proposals.GetValueOrDefault(f.Id)).OfType<Proposal>().ToList();
            var kept = decided.FirstOrDefault(p => p.Status == ProposalStatus.Rejected && p.Reason == Kept)?.ListingId;
            var open = members.Any(f => f.Status == FindingStatus.Open);
            var exportedRemoval = decided.Any(p => p.ExportId is not null && IsRemoval(p));
            var status = open || decided.Count == 0 ? Open : kept is not null ? Kept : NotDuplicates;
            var allowedKeep = open && exportedRemoval
                ? AllowedKeepIds(decided, members.ToDictionary(f => f.ListingId, f => listings[f.ListingId].Ref))
                : null;
            var reasons = (members[0].Params.GetValueOrDefault("reasons") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
            result.Add(new DuplicateGroupResponse(
                group.Key,
                reasons,
                status,
                kept,
                exportedRemoval || (!open && decided.Any(p => p.ExportId is not null)),
                members.Select(f => listings[f.ListingId]).OrderBy(l => l.FirstSeenAt).ThenBy(l => l.Id).Select(l => new DuplicateListing(
                    l.Id,
                    members.First(f => f.ListingId == l.Id).Id,
                    l.Ref,
                    l.Title,
                    l.Description,
                    l.PriceAmount,
                    l.PriceCurrency,
                    l.PricePeriod,
                    l.Location,
                    l.Category,
                    l.Attributes,
                    l.Photos.OrderBy(p => p.Position).Select(p => p.SourceUrl).Take(6).ToList(),
                    links.GetValueOrDefault(l.Id),
                    l.FirstSeenAt,
                    l.LastSeenAt)).ToList(),
                allowedKeep));
        }

        return result;
    }
}
