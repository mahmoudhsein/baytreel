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
    IReadOnlyList<DuplicateListing> Listings);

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
            .Where(f => f.CheckCode == NearDuplicateRule.RuleCode && f.Status == FindingStatus.Open)
            .ToListAsync(cancellationToken);
        var groups = await ResponsesAsync(core, fix, findings, cancellationToken);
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
        if (action == "keep" && (request.Keep is not { } keepId || findings.All(f => f.ListingId != keepId)))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["keep"] = [request.Keep is null ? ValidationCodes.Required : ValidationCodes.Unsupported],
            });
        }

        var ids = findings.Select(f => f.Id).ToList();
        var existing = await fix.Proposals.Where(p => ids.Contains(p.FindingId)).ToListAsync(cancellationToken);
        if (existing.Any(p => p.ExportId is not null))
        {
            return FixErrorCodes.Exported();
        }

        var now = time.GetUtcNow();
        var listingIds = findings.Select(f => f.ListingId).ToList();
        var refs = await core.Listings.AsNoTracking().Where(l => listingIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, l => l.Ref, cancellationToken);
        fix.Proposals.RemoveRange(existing);
        foreach (var finding in findings)
        {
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
        return TypedResults.Ok(group);
    }

    /// <summary>Takes a group decision back: its findings open again. Not once a removal went out in an export.</summary>
    private static async Task<Results<NoContent, ProblemHttpResult>> Undo(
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
        return all.Where(f => f.Params.GetValueOrDefault("group") == key).ToList();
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
            var status = decided.Count == 0 ? Open : kept is not null ? Kept : NotDuplicates;
            var reasons = (members[0].Params.GetValueOrDefault("reasons") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
            result.Add(new DuplicateGroupResponse(
                group.Key,
                reasons,
                status,
                kept,
                decided.Any(p => p.ExportId is not null),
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
                    l.LastSeenAt)).ToList()));
        }

        return result;
    }
}
