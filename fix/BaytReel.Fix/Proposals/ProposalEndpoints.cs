using BaytReel.Core.Audit;
using BaytReel.Core.Checks;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Products;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Web;
using BaytReel.Fix.Data;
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
    DateTimeOffset DecidedAt);

/// <summary>A listing with open findings, for the review queue.</summary>
public sealed record QueueItem(Guid ListingId, string? Ref, string? Title, int OpenFindings, int Serious, int Missing, int Polish);

public sealed record QueuePage(IReadOnlyList<QueueItem> Items, int Total, int Page, int PageSize);

public static class FixErrorCodes
{
    /// <summary>A later sync no longer finds the problem, so there is nothing to decide.</summary>
    public const string FindingClosed = "finding_closed";
}

/// <summary>
/// The Fix review (architecture §5, step 4): the queue of listings with open findings, and per
/// finding approve, edit then approve, reject, or undo. Agents and up decide; viewers and support
/// views only read. Every decision goes to the audit log.
/// </summary>
public static class ProposalEndpoints
{
    public const int MaxPageSize = 100;
    public const int MaxValueLength = 4000;
    public const int MaxReasonLength = 500;

    public static IEndpointRouteBuilder MapProposalEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/fix").WithTags("Fix").RequireAgency().RequireProduct(Product.Fix);
        group.MapGet("/queue", Queue).WithName("FixQueue");
        group.MapGet("/listings/{id:guid}/proposals", ForListing).WithName("FixListingProposals");
        group.MapPost("/findings/{id:guid}/decision", Decide).RequireAgency(MemberRole.Agent).WithName("FixDecide");
        group.MapDelete("/findings/{id:guid}/decision", Undo).RequireAgency(MemberRole.Agent).WithName("FixUndoDecision");
        return app;
    }

    private static async Task<Results<Ok<QueuePage>, ValidationProblem>> Queue(
        CoreDbContext db,
        string? kind,
        string? severity,
        string? code,
        int page = 1,
        int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        var errors = new Dictionary<string, string[]>();
        var parsedKind = kind is null ? null : ParseEnum<FindingKind>(kind, "kind", errors);
        var parsedSeverity = severity is null ? null : ParseEnum<FindingSeverity>(severity, "severity", errors);
        if (page < 1)
        {
            errors["page"] = [ValidationCodes.OutOfRange];
        }

        if (pageSize is < 1 or > MaxPageSize)
        {
            errors["pageSize"] = [ValidationCodes.OutOfRange];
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

        if (parsedSeverity is { } s)
        {
            open = open.Where(f => f.Severity == s);
        }

        if (code is not null)
        {
            open = open.Where(f => f.CheckCode == code);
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
                          select new QueueItem(l.Id, l.Ref, l.Title, g.Count, g.Serious, g.Missing, g.Polish))
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        return TypedResults.Ok(new QueuePage(rows, total, page, pageSize));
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

    /// <summary>Takes a decision back: the finding is open again and the proposal is gone (until exports exist).</summary>
    private static async Task<Results<NoContent, ProblemHttpResult>> Undo(
        Guid id, CoreDbContext core, FixDbContext fix, AuditLog audit, CancellationToken cancellationToken)
    {
        var finding = await core.Findings.SingleOrDefaultAsync(f => f.Id == id, cancellationToken);
        var proposal = finding is null ? null : await fix.Proposals.SingleOrDefaultAsync(p => p.FindingId == id, cancellationToken);
        if (finding is null || proposal is null)
        {
            return Problems.NotFound();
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

    private static async Task<Dictionary<Guid, string?>> NamesAsync(CoreDbContext core, IEnumerable<Guid> userIds, CancellationToken cancellationToken)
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
            names.GetValueOrDefault(p.DecidedByUserId), p.DecidedAt);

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
