using BaytReel.Core.Audit;
using BaytReel.Core.Checks;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Products;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Verticals;
using BaytReel.Core.Web;
using BaytReel.Fix.Data;
using BaytReel.Fix.Duplicates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Fix.Proposals;

/// <summary>"approve", "edit" (approve another value) or "reject".</summary>
public sealed record DecisionRequest(string? Action, string? Value, string? Reason);

public sealed record ProposalResponse(
    Guid Id,
    Guid FindingId,
    Guid ListingId,
    string? Field,
    string? OldValue,
    string? NewValue,
    ProposalStatus Status,
    string? Reason,
    Guid DecidedByUserId,
    string? DecidedByName,
    DateTimeOffset DecidedAt,
    bool Exported);

/// <summary>A listing with open findings, for the review queue; <c>AiReviewed</c> once the AI review has read it.</summary>
public sealed record QueueItem(Guid ListingId, string? Ref, string? Title, int OpenFindings, int Serious, int Missing, int Polish, string? PhotoUrl = null, bool AiReviewed = false, string? Agent = null);

/// <summary>An agent named in REFs and how many listings in the queue are theirs; <c>Agent</c> null for REFs that name none.</summary>
public sealed record QueueAgent(string? Agent, int Listings);

/// <summary>
/// <c>Agents</c> is empty when the agency's REF pattern names no agent; it ignores the agent filter itself.
/// <c>Reviewing</c> is everyone else with a listing open in the review now.
/// </summary>
public sealed record QueuePage(
    IReadOnlyList<QueueItem> Items,
    int Total,
    int Page,
    int PageSize,
    IReadOnlyList<QueueAgent>? Agents = null,
    IReadOnlyList<Assignments.TeamMember>? Reviewing = null);

/// <summary>
/// Approve every open finding of one check and kind (confirmed when left out) that <see cref="BulkPolicy"/> allows;
/// <c>ExpectedCount</c> is what the reviewer saw.
/// </summary>
public sealed record BulkApproveRequest(string? Code, int? ExpectedCount, string? Kind = null);

public sealed record BulkApproveResponse(Guid BatchId, int Approved);

public static class FixErrorCodes
{
    /// <summary>The number of matching findings changed since the reviewer looked; they should look again.</summary>
    public const string CountChanged = "count_changed";

    /// <summary>A later sync no longer finds the problem, so there is nothing to decide.</summary>
    public const string FindingClosed = "finding_closed";

    /// <summary>The decision already went to the agency in an export, so it can't be changed or undone here.</summary>
    public const string AlreadyExported = "already_exported";

    /// <summary>No approved fix is waiting for an export.</summary>
    public const string NothingToExport = "nothing_to_export";

    /// <summary>This check can't be approved all at once (verify findings, duplicates), or not yet (a likely check before its sample).</summary>
    public const string BulkNotAllowed = "bulk_not_allowed";

    internal static ProblemHttpResult Exported() =>
        Problems.WithCode(StatusCodes.Status409Conflict, AlreadyExported, "This decision was already exported.");
}

/// <summary>
/// The Fix review (architecture §5, step 4): the queue of listings with open findings, and per
/// finding approve, edit then approve, reject, or undo. Everyone in the agency decides; support
/// views only read. Every decision goes to the audit log.
/// </summary>
public static class ProposalEndpoints
{
    public const int MaxPageSize = 100;

    /// <summary>The <c>agent</c> filter value for listings whose REF names no agent.</summary>
    public const string NoAgent = "_none";
    public const int MaxValueLength = 4000;
    public const int MaxReasonLength = 500;

    public static IEndpointRouteBuilder MapProposalEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/fix").WithTags("Fix").RequireAgency().RequireProduct(Product.Fix);
        group.MapGet("/queue", Queue).WithName("FixQueue");
        group.MapGet("/listings/{id:guid}/proposals", ForListing).WithName("FixListingProposals");
        group.MapPost("/findings/{id:guid}/decision", Decide).RequireAgency(MemberRole.Staff).WithName("FixDecide");
        group.MapDelete("/findings/{id:guid}/decision", Undo).RequireAgency(MemberRole.Staff).WithName("FixUndoDecision");
        group.MapPost("/bulk-approve", BulkApprove).RequireAgency(MemberRole.Staff).WithName("FixBulkApprove");
        group.MapDelete("/bulk/{batchId:guid}", UndoBulk).RequireAgency(MemberRole.Staff).WithName("FixUndoBulk");
        return app;
    }

    private static async Task<Results<Ok<QueuePage>, ValidationProblem>> Queue(
        CoreDbContext db,
        FixDbContext fix,
        string? kind,
        string? action,
        string? severity,
        string? code,
        bool? aiReviewed,
        string? agent,
        ITenantContext tenant,
        TimeProvider time,
        int page = 1,
        int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        var errors = new Dictionary<string, string[]>();
        var parsedKind = kind is null ? null : ParseEnum<FindingKind>(kind, "kind", errors);
        var parsedSeverity = severity is null ? null : ParseEnum<FindingSeverity>(severity, "severity", errors);
        if (action is not (null or "fix" or "check"))
        {
            errors["action"] = [ValidationCodes.Unsupported];
        }

        if (page < 1)
        {
            errors["page"] = [ValidationCodes.OutOfRange];
        }

        if (pageSize is < 1 or > MaxPageSize)
        {
            errors["pageSize"] = [ValidationCodes.OutOfRange];
        }

        var agents = await Exports.AgentRefs.ForAgencyAsync(db, cancellationToken);
        if (agent is not null && !agents.NamesAgents)
        {
            errors["agent"] = [ValidationCodes.NotAllowed];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var open = db.Findings.AsNoTracking().Where(f => f.Status == FindingStatus.Open);
        if (parsedKind is { } k)
        {
            open = open.Where(f => f.Kind == k);
        }

        // What staff see: "fix" when there is a value to apply, "check" when a person has to look.
        if (action == "fix")
        {
            open = open.Where(f => f.Kind != FindingKind.Verify && f.SuggestedValue != null);
        }
        else if (action == "check")
        {
            open = open.Where(f => f.Kind == FindingKind.Verify || f.SuggestedValue == null);
        }

        if (parsedSeverity is { } s)
        {
            open = open.Where(f => f.Severity == s);
        }

        if (code is not null)
        {
            open = open.Where(f => f.CheckCode == code);
        }

        // Listings the AI review has read (any run). They live in the fix schema, so they come as a list of ids.
        var reviewed = await fix.AiReviewedListings.AsNoTracking().Select(r => r.ListingId).ToListAsync(cancellationToken);
        if (aiReviewed is { } wanted)
        {
            open = wanted ? open.Where(f => reviewed.Contains(f.ListingId)) : open.Where(f => !reviewed.Contains(f.ListingId));
        }

        // The agent is read from the REF with the agency's pattern, which SQL can't run: work out each queued
        // listing's agent in memory (a queue is at most a few thousand listings), then filter by id.
        List<QueueAgent> agentCounts = [];
        Dictionary<Guid, string?> agentOf = [];
        if (agents.NamesAgents)
        {
            var refs = await (from id in open.Select(f => f.ListingId).Distinct()
                              join l in db.Listings.AsNoTracking() on id equals l.Id
                              select new { l.Id, l.Ref }).ToListAsync(cancellationToken);
            agentOf = refs.ToDictionary(r => r.Id, r => agents.AgentOf(r.Ref));
            agentCounts = agentOf.Values.GroupBy(a => a)
                .Select(g => new QueueAgent(g.Key, g.Count()))
                .OrderBy(a => a.Agent is null).ThenByDescending(a => a.Listings).ThenBy(a => a.Agent, StringComparer.Ordinal)
                .ToList();
            if (agent is not null)
            {
                var wantedAgent = agent == NoAgent ? null : agent.Trim().ToUpperInvariant();
                var ids = agentOf.Where(p => p.Value == wantedAgent).Select(p => p.Key).ToList();
                open = open.Where(f => ids.Contains(f.ListingId));
            }
        }

        var grouped = open.GroupBy(f => f.ListingId).Select(g => new
        {
            ListingId = g.Key,
            Count = g.Count(),
            Serious = g.Count(f => f.Severity == FindingSeverity.Serious),
            Missing = g.Count(f => f.Severity == FindingSeverity.Missing),
            Polish = g.Count(f => f.Severity == FindingSeverity.Polish),
        });
        var total = await grouped.CountAsync(cancellationToken);
        // Worst first: serious problems, then the most findings; ties by REF so pages are stable.
        var rows = await (from g in grouped
                          join l in db.Listings.AsNoTracking() on g.ListingId equals l.Id
                          orderby g.Serious descending, g.Missing descending, g.Count descending, l.Ref, l.Id
                          select new QueueItem(l.Id, l.Ref, l.Title, g.Count, g.Serious, g.Missing, g.Polish,
                              l.Photos.OrderBy(p => p.Position).Select(p => p.SourceUrl).FirstOrDefault()))
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        var reviewedSet = reviewed.ToHashSet();
        rows = rows.Select(r => r with
        {
            AiReviewed = reviewedSet.Contains(r.ListingId),
            Agent = agentOf.GetValueOrDefault(r.ListingId),
        }).ToList();
        var reviewing = await Assignments.PresenceEndpoints.ReviewingAsync(db, fix, tenant, time, null, cancellationToken);
        return TypedResults.Ok(new QueuePage(rows, total, page, pageSize, agentCounts, reviewing));
    }

    private static async Task<Results<Ok<List<ProposalResponse>>, ProblemHttpResult>> ForListing(
        Guid id, CoreDbContext core, FixDbContext fix, CancellationToken cancellationToken)
    {
        if (!await core.Listings.AnyAsync(l => l.Id == id, cancellationToken))
        {
            return Problems.NotFound();
        }

        var proposals = await fix.Proposals.AsNoTracking().Where(p => p.ListingId == id).OrderBy(p => p.DecidedAt).ToListAsync(cancellationToken);
        var names = await NamesAsync(core, proposals.Select(p => p.DecidedByUserId), cancellationToken);
        return TypedResults.Ok(proposals.Select(p => Response(p, names)).ToList());
    }

    private static async Task<Results<Ok<ProposalResponse>, ValidationProblem, ProblemHttpResult>> Decide(
        Guid id,
        DecisionRequest request,
        CoreDbContext core,
        FixDbContext fix,
        ITenantContext tenant,
        AuditLog audit,
        VerticalRegistry verticals,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var finding = await core.Findings.SingleOrDefaultAsync(f => f.Id == id, cancellationToken);
        if (finding is null)
        {
            return Problems.NotFound();
        }

        if (finding.Status == FindingStatus.Resolved)
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, FixErrorCodes.FindingClosed, "A later sync no longer finds this problem.");
        }

        // Duplicate decisions are atomic for the group, never an individual approval.
        if (finding.CheckCode == NearDuplicateRule.RuleCode)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["action"] = [ValidationCodes.NotAllowed] });
        }

        var action = request.Action?.Trim().ToLowerInvariant();
        var value = request.Value?.Trim();
        var reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();
        var errors = new Dictionary<string, string[]>();
        ProposalStatus status;
        string? newValue = null;
        switch (action)
        {
            case "approve":
                status = ProposalStatus.Approved;
                newValue = finding.SuggestedValue;
                break;
            case "edit":
                status = ProposalStatus.Edited;
                newValue = value;
                if (finding.Field is null)
                {
                    errors["action"] = [ValidationCodes.NotAllowed];
                }
                else if (string.IsNullOrEmpty(value))
                {
                    errors["value"] = [ValidationCodes.Required];
                }
                else if (value.Length > MaxValueLength)
                {
                    errors["value"] = [ValidationCodes.TooLong];
                }
                else
                {
                    var vertical = await core.Listings.AsNoTracking().Where(l => l.Id == finding.ListingId)
                        .Select(l => l.Vertical).SingleOrDefaultAsync(cancellationToken);
                    if (vertical is not null && verticals.Exists(vertical))
                    {
                        var (normalized, error) = EditedValue.Normalize(finding.Field, value, verticals.Get(vertical));
                        if (error is not null)
                        {
                            errors["value"] = [error];
                        }

                        newValue = normalized;
                    }
                }

                break;
            case "reject":
                status = ProposalStatus.Rejected;
                break;
            default:
                status = default;
                errors["action"] = [action is null ? ValidationCodes.Required : ValidationCodes.Unsupported];
                break;
        }

        if (reason is { Length: > MaxReasonLength })
        {
            errors["reason"] = [ValidationCodes.TooLong];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var now = time.GetUtcNow();
        await using var transaction = await core.BeginSharedTransactionAsync(fix, cancellationToken);
        var proposal = await fix.Proposals.SingleOrDefaultAsync(p => p.FindingId == id, cancellationToken);
        if (proposal?.ExportId is not null)
        {
            return FixErrorCodes.Exported();
        }

        var before = proposal is null ? null : new { proposal.Status, proposal.NewValue };
        if (proposal is null)
        {
            proposal = new Proposal { Id = Guid.CreateVersion7(now), FindingId = id, ListingId = finding.ListingId };
            fix.Proposals.Add(proposal);
        }

        proposal.Field = finding.Field;
        proposal.OldValue = finding.CurrentValue;
        proposal.NewValue = newValue;
        proposal.Status = status;
        proposal.Reason = reason;
        proposal.DecidedByUserId = tenant.UserId!.Value;
        proposal.DecidedAt = now;
        // Decided one by one now, so undoing the bulk approval leaves it alone.
        proposal.BatchId = null;

        finding.Status = status == ProposalStatus.Rejected ? FindingStatus.Rejected : FindingStatus.Accepted;
        finding.ClosedAt = now;
        audit.Record(core, $"fix.finding_{status.ToString().ToLowerInvariant()}", "finding", id.ToString(),
            before: before,
            after: new { finding.ListingId, finding.CheckCode, proposal.Field, proposal.OldValue, proposal.NewValue },
            reason: reason);
        await fix.SaveChangesAsync(cancellationToken);
        await core.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        var names = await NamesAsync(core, [proposal.DecidedByUserId], cancellationToken);
        return TypedResults.Ok(Response(proposal, names));
    }

    /// <summary>Takes a decision back: the finding is open again and the proposal is gone. Not once it is exported.</summary>
    private static async Task<Results<NoContent, ProblemHttpResult>> Undo(
        Guid id, CoreDbContext core, FixDbContext fix, AuditLog audit, CancellationToken cancellationToken)
    {
        var finding = await core.Findings.SingleOrDefaultAsync(f => f.Id == id, cancellationToken);
        var proposal = finding is null ? null : await fix.Proposals.SingleOrDefaultAsync(p => p.FindingId == id, cancellationToken);
        if (finding is null || proposal is null)
        {
            return Problems.NotFound();
        }

        if (proposal.ExportId is not null)
        {
            return FixErrorCodes.Exported();
        }

        // History's individual Undo must also undo the whole duplicate group. Otherwise
        // the kept member could reopen even after another member's removal was exported.
        if (finding.CheckCode == NearDuplicateRule.RuleCode && finding.Params.GetValueOrDefault("group") is { } key)
        {
            return await DuplicateEndpoints.Undo(key, core, fix, audit, cancellationToken);
        }

        await using var transaction = await core.BeginSharedTransactionAsync(fix, cancellationToken);
        fix.Proposals.Remove(proposal);
        if (finding.Status is FindingStatus.Accepted or FindingStatus.Rejected)
        {
            finding.Status = FindingStatus.Open;
            finding.ClosedAt = null;
        }

        audit.Record(core, "fix.decision_undone", "finding", id.ToString(),
            before: new { proposal.Status, proposal.NewValue }, after: new { finding.Status });
        await fix.SaveChangesAsync(cancellationToken);
        await core.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// Bulk approve (architecture §5): only within one check and kind, as <see cref="BulkPolicy"/> allows (confirmed rule
    /// findings; likely findings with a suggestion once a sample was approved one by one), and only as many as the
    /// reviewer saw.
    /// </summary>
    private static async Task<Results<Ok<BulkApproveResponse>, ValidationProblem, ProblemHttpResult>> BulkApprove(
        BulkApproveRequest request,
        CoreDbContext core,
        FixDbContext fix,
        ITenantContext tenant,
        AuditLog audit,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var code = request.Code?.Trim();
        var errors = new Dictionary<string, string[]>();
        var kind = request.Kind is null ? FindingKind.Confirmed : ParseEnum<FindingKind>(request.Kind, "kind", errors);
        if (string.IsNullOrEmpty(code))
        {
            errors["code"] = [ValidationCodes.Required];
        }

        if (request.ExpectedCount is not > 0)
        {
            errors["expectedCount"] = [request.ExpectedCount is null ? ValidationCodes.Required : ValidationCodes.OutOfRange];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var mode = BulkPolicy.ModeFor(code!, kind!.Value);
        if (mode == BulkMode.AfterSample)
        {
            var sample = await SampleAsync(core, fix, code!, kind.Value, cancellationToken);
            if (!BulkPolicy.SampleUnlocks(sample.Decided, sample.Approved))
            {
                mode = BulkMode.Never;
            }
        }

        if (mode == BulkMode.Never)
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, FixErrorCodes.BulkNotAllowed, "This check can't be approved all at once.");
        }

        var now = time.GetUtcNow();
        await using var transaction = await core.BeginSharedTransactionAsync(fix, cancellationToken);
        var matching = core.Findings.Where(f => f.Status == FindingStatus.Open && f.Kind == kind && f.CheckCode == code);
        matching = matching.Where(f => f.Source == FindingSource.Rule && f.SuggestedValue != null);
        var findings = await matching.ToListAsync(cancellationToken);
        if (findings.Count != request.ExpectedCount)
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, FixErrorCodes.CountChanged, "The number of matching findings changed. Look again.");
        }

        var batchId = Guid.CreateVersion7(now);
        var ids = findings.Select(f => f.Id).ToList();
        // An open finding normally has no proposal; drop any left over so each finding keeps one.
        await fix.Proposals.Where(p => ids.Contains(p.FindingId)).ExecuteDeleteAsync(cancellationToken);
        foreach (var finding in findings)
        {
            fix.Proposals.Add(new Proposal
            {
                Id = Guid.CreateVersion7(now),
                FindingId = finding.Id,
                ListingId = finding.ListingId,
                Field = finding.Field,
                OldValue = finding.CurrentValue,
                NewValue = finding.SuggestedValue,
                Status = ProposalStatus.Approved,
                BatchId = batchId,
                DecidedByUserId = tenant.UserId!.Value,
                DecidedAt = now,
            });
            finding.Status = FindingStatus.Accepted;
            finding.ClosedAt = now;
        }

        audit.Record(core, "fix.bulk_approved", "fix_batch", batchId.ToString(),
            after: new { CheckCode = code, Kind = kind, Count = findings.Count, FindingIds = ids });
        await fix.SaveChangesAsync(cancellationToken);
        await core.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return TypedResults.Ok(new BulkApproveResponse(batchId, findings.Count));
    }

    /// <summary>
    /// Undoes a bulk approval: its proposals that nobody has decided again since, and that no export
    /// carried yet, are removed and their findings reopen.
    /// </summary>
    private static async Task<Results<Ok<BulkApproveResponse>, ProblemHttpResult>> UndoBulk(
        Guid batchId, CoreDbContext core, FixDbContext fix, AuditLog audit, CancellationToken cancellationToken)
    {
        await using var transaction = await core.BeginSharedTransactionAsync(fix, cancellationToken);
        var all = await fix.Proposals.Where(p => p.BatchId == batchId).ToListAsync(cancellationToken);
        if (all.Count == 0)
        {
            return Problems.NotFound();
        }

        // What an export already carried to the agency stays decided.
        var proposals = all.Where(p => p.ExportId is null).ToList();
        if (proposals.Count == 0)
        {
            return FixErrorCodes.Exported();
        }

        var ids = proposals.Select(p => p.FindingId).ToList();
        var findings = await core.Findings.Where(f => ids.Contains(f.Id) && f.Status == FindingStatus.Accepted).ToListAsync(cancellationToken);
        foreach (var finding in findings)
        {
            finding.Status = FindingStatus.Open;
            finding.ClosedAt = null;
        }

        fix.Proposals.RemoveRange(proposals);
        audit.Record(core, "fix.bulk_undone", "fix_batch", batchId.ToString(), after: new { Count = proposals.Count });
        await fix.SaveChangesAsync(cancellationToken);
        await core.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return TypedResults.Ok(new BulkApproveResponse(batchId, proposals.Count));
    }

    /// <summary>
    /// One-by-one decisions on findings of this check and kind (not made by a bulk approval), and how many of them
    /// approved the suggestion as it was. Decisions undone are gone, so they don't count.
    /// </summary>
    internal static async Task<(int Decided, int Approved)> SampleAsync(
        CoreDbContext core, FixDbContext fix, string code, FindingKind kind, CancellationToken cancellationToken)
    {
        var findingIds = await core.Findings.AsNoTracking()
            .Where(f => f.CheckCode == code && f.Kind == kind && f.Source == FindingSource.Rule && f.SuggestedValue != null
                && f.Status != FindingStatus.Open && f.Status != FindingStatus.Resolved)
            .Select(f => f.Id).ToListAsync(cancellationToken);
        var decisions = await fix.Proposals.AsNoTracking()
            .Where(p => p.BatchId == null && findingIds.Contains(p.FindingId))
            .GroupBy(p => p.Status).Select(g => new { g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);
        return (decisions.Sum(d => d.Count), decisions.Where(d => d.Key == ProposalStatus.Approved).Sum(d => d.Count));
    }

    internal static async Task<Dictionary<Guid, string?>> NamesAsync(CoreDbContext core, IEnumerable<Guid> userIds, CancellationToken cancellationToken)
    {
        var ids = userIds.Distinct().ToList();
        // Members of the current agency only (RLS on memberships): the agency's name for them, else
        // their own; never phone numbers. A platform admin who isn't a member has no name here.
        return await (from m in core.Memberships.AsNoTracking()
                      join u in core.Users.AsNoTracking() on m.UserId equals u.Id
                      where ids.Contains(u.Id)
                      select new { u.Id, Name = m.DisplayName ?? u.Name })
            .ToDictionaryAsync(u => u.Id, u => (string?)u.Name, cancellationToken);
    }

    private static ProposalResponse Response(Proposal p, Dictionary<Guid, string?> names) =>
        new(p.Id, p.FindingId, p.ListingId, p.Field, p.OldValue, p.NewValue, p.Status, p.Reason, p.DecidedByUserId,
            names.GetValueOrDefault(p.DecidedByUserId), p.DecidedAt, p.ExportId is not null);

    private static T? ParseEnum<T>(string value, string name, Dictionary<string, string[]> errors) where T : struct, Enum
    {
        if (Enum.TryParse<T>(value.Replace("_", ""), ignoreCase: true, out var parsed) && Enum.IsDefined(parsed))
        {
            return parsed;
        }

        errors[name] = [ValidationCodes.Unsupported];
        return null;
    }
}
