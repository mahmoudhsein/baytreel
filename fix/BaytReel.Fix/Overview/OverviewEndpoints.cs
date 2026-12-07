using BaytReel.Core.Checks;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Listings;
using BaytReel.Core.Products;
using BaytReel.Core.Web;
using BaytReel.Fix.Data;
using BaytReel.Fix.Proposals;
using BaytReel.Fix.Verification;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Fix.Overview;

/// <summary>The catalogue at a glance: how many listings were checked, how many are fine, how many changes wait.</summary>
public sealed record OverviewTotals(int ListingsChecked, int ListingsFine, int ListingsWithIssues, int OpenChanges);

/// <summary>Decisions so far; <c>Total</c> is decided plus still open.</summary>
public sealed record OverviewProgress(int Handled, int Total, int Approved, int Edited, int Rejected, int Exported);

/// <summary>One finding shown as the group's example: a real before and after from the agency's own listings.</summary>
public sealed record GroupExample(
    Guid FindingId,
    Guid ListingId,
    string? ListingRef,
    string? ListingTitle,
    string? PhotoUrl,
    string? Field,
    string? CurrentValue,
    string? SuggestedValue,
    Dictionary<string, string> Params);

/// <summary>
/// Whether the group can be approved at once (<see cref="BulkPolicy"/>): <c>Count</c> is how many would be;
/// <c>SampleDecided</c>/<c>SampleApproved</c> show how far a likely check is towards <c>SampleNeeded</c>.
/// </summary>
public sealed record GroupBulk(BulkMode Mode, bool Unlocked, int Count, int SampleDecided, int SampleApproved, int SampleNeeded);

/// <summary>Open findings of one check and kind.</summary>
public sealed record IssueGroup(string CheckCode, FindingKind Kind, FindingSeverity Severity, int Count, int Listings, GroupExample Example, GroupBulk Bulk);

public sealed record KindCount(FindingKind Kind, int Count, int Groups);

/// <param name="Verification">Exported fixes against what the agency's site shows (§5, step 6).</param>
public sealed record FixOverview(
    OverviewTotals Totals,
    OverviewProgress Progress,
    IReadOnlyList<KindCount> Kinds,
    IReadOnlyList<IssueGroup> Groups,
    VerificationSummary Verification);

/// <summary>A decision on one finding, or a bulk approval shown as one line.</summary>
public sealed record RecentDecision(
    Guid? FindingId,
    Guid? BatchId,
    Guid? ListingId,
    string? ListingRef,
    string? CheckCode,
    ProposalStatus Status,
    int Count,
    string? NewValue,
    string? DecidedByName,
    DateTimeOffset DecidedAt,
    bool Exported);

/// <summary>
/// The Fix overview (architecture §5, step 4): totals, progress and the open findings grouped by issue, each with an
/// example, for the review home; and the team's recent decisions with undo.
/// </summary>
public static class OverviewEndpoints
{
    public const int MaxRecent = 50;

    public static IEndpointRouteBuilder MapOverviewEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/fix").WithTags("Fix").RequireAgency().RequireProduct(Product.Fix);
        group.MapGet("/overview", Get).WithName("FixOverview");
        group.MapGet("/decisions", Recent).WithName("FixRecentDecisions");
        return app;
    }

    private static readonly ListingStatus[] Checked = [ListingStatus.Active, ListingStatus.PossiblyRemoved];

    private static async Task<Ok<FixOverview>> Get(CoreDbContext core, FixDbContext fix, CancellationToken cancellationToken)
    {
        var open = core.Findings.AsNoTracking().Where(f => f.Status == FindingStatus.Open);
        var listingsChecked = await core.Listings.AsNoTracking().CountAsync(l => Checked.Contains(l.Status), cancellationToken);
        var withIssues = await open.Select(f => f.ListingId).Distinct().CountAsync(cancellationToken);

        var counts = await open
            .GroupBy(f => new { f.CheckCode, f.Kind })
            .Select(g => new
            {
                g.Key.CheckCode,
                g.Key.Kind,
                Count = g.Count(),
                Listings = g.Select(f => f.ListingId).Distinct().Count(),
                Serious = g.Count(f => f.Severity == FindingSeverity.Serious),
                Missing = g.Count(f => f.Severity == FindingSeverity.Missing),
                WithSuggestion = g.Count(f => f.SuggestedValue != null),
                FromRules = g.Count(f => f.Source == FindingSource.Rule),
            })
            .ToListAsync(cancellationToken);

        var groups = new List<IssueGroup>();
        foreach (var c in counts)
        {
            // The example: preferably one with a suggestion, so the card can show a before and after.
            var example = await (from f in open
                                 join l in core.Listings.AsNoTracking() on f.ListingId equals l.Id
                                 where f.CheckCode == c.CheckCode && f.Kind == c.Kind
                                 orderby f.SuggestedValue == null, f.CreatedAt, f.Id
                                 select new GroupExample(f.Id, f.ListingId, l.Ref, l.Title,
                                     l.Photos.OrderBy(p => p.Position).Select(p => p.SourceUrl).FirstOrDefault(),
                                     f.Field, f.CurrentValue, f.SuggestedValue, f.Params))
                .FirstAsync(cancellationToken);
            var mode = BulkPolicy.ModeFor(c.CheckCode, c.Kind);
            var bulk = mode switch
            {
                BulkMode.Allowed => new GroupBulk(mode, c.FromRules > 0, c.FromRules, 0, 0, 0),
                BulkMode.AfterSample => await SampleBulkAsync(core, fix, c.CheckCode, c.Kind, c.WithSuggestion, cancellationToken),
                _ => new GroupBulk(mode, false, 0, 0, 0, 0),
            };
            var severity = c.Serious > 0 ? FindingSeverity.Serious : c.Missing > 0 ? FindingSeverity.Missing : FindingSeverity.Polish;
            groups.Add(new IssueGroup(c.CheckCode, c.Kind, severity, c.Count, c.Listings, example, bulk));
        }

        // Kind tabs in review order; inside each, serious first, then the biggest groups.
        groups = groups.OrderBy(g => g.Kind).ThenBy(g => g.Severity).ThenByDescending(g => g.Count).ThenBy(g => g.CheckCode, StringComparer.Ordinal).ToList();
        var kinds = Enum.GetValues<FindingKind>()
            .Select(k => new KindCount(k, groups.Where(g => g.Kind == k).Sum(g => g.Count), groups.Count(g => g.Kind == k)))
            .ToList();

        var decided = await fix.Proposals.AsNoTracking()
            .GroupBy(p => new { p.Status, Exported = p.ExportId != null })
            .Select(g => new { g.Key.Status, g.Key.Exported, Count = g.Count() })
            .ToListAsync(cancellationToken);
        var openChanges = counts.Sum(c => c.Count);
        var handled = decided.Sum(d => d.Count);
        var progress = new OverviewProgress(
            handled,
            handled + openChanges,
            decided.Where(d => d.Status == ProposalStatus.Approved).Sum(d => d.Count),
            decided.Where(d => d.Status == ProposalStatus.Edited).Sum(d => d.Count),
            decided.Where(d => d.Status == ProposalStatus.Rejected).Sum(d => d.Count),
            decided.Where(d => d.Exported).Sum(d => d.Count));

        return TypedResults.Ok(new FixOverview(
            new OverviewTotals(listingsChecked, Math.Max(0, listingsChecked - withIssues), withIssues, openChanges),
            progress, kinds, groups, await VerificationEndpoints.SummaryAsync(fix, cancellationToken)));
    }

    private static async Task<GroupBulk> SampleBulkAsync(
        CoreDbContext core, FixDbContext fix, string code, FindingKind kind, int eligible, CancellationToken cancellationToken)
    {
        var (decidedCount, approved) = await ProposalEndpoints.SampleAsync(core, fix, code, kind, cancellationToken);
        return new GroupBulk(BulkMode.AfterSample, eligible > 0 && BulkPolicy.SampleUnlocks(decidedCount, approved), eligible,
            decidedCount, approved, BulkPolicy.SampleSize);
    }

    /// <summary>The latest decisions, newest first; a bulk approval is one line with its count.</summary>
    private static async Task<Results<Ok<List<RecentDecision>>, ValidationProblem>> Recent(
        CoreDbContext core, FixDbContext fix, int limit = 20, CancellationToken cancellationToken = default)
    {
        if (limit is < 1 or > MaxRecent)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["limit"] = [ValidationCodes.OutOfRange] });
        }

        var singles = await fix.Proposals.AsNoTracking().Where(p => p.BatchId == null)
            .OrderByDescending(p => p.DecidedAt).ThenByDescending(p => p.Id).Take(limit)
            .ToListAsync(cancellationToken);
        var batches = await fix.Proposals.AsNoTracking().Where(p => p.BatchId != null)
            .GroupBy(p => p.BatchId!.Value)
            .Select(g => new
            {
                BatchId = g.Key,
                Count = g.Count(),
                Waiting = g.Count(p => p.ExportId == null),
                DecidedAt = g.Max(p => p.DecidedAt),
                DecidedBy = g.Select(p => p.DecidedByUserId).First(),
                FindingId = g.Select(p => p.FindingId).First(),
            })
            .OrderByDescending(b => b.DecidedAt).Take(limit)
            .ToListAsync(cancellationToken);

        var findingIds = singles.Select(p => p.FindingId).Concat(batches.Select(b => b.FindingId)).ToList();
        var findings = await (from f in core.Findings.AsNoTracking()
                              join l in core.Listings.AsNoTracking() on f.ListingId equals l.Id
                              where findingIds.Contains(f.Id)
                              select new { f.Id, f.CheckCode, l.Ref })
            .ToDictionaryAsync(f => f.Id, cancellationToken);
        var names = await ProposalEndpoints.NamesAsync(core, singles.Select(p => p.DecidedByUserId).Concat(batches.Select(b => b.DecidedBy)), cancellationToken);

        var items = singles.Select(p => new RecentDecision(p.FindingId, null, p.ListingId, findings.GetValueOrDefault(p.FindingId)?.Ref,
                findings.GetValueOrDefault(p.FindingId)?.CheckCode, p.Status, 1, p.NewValue, names.GetValueOrDefault(p.DecidedByUserId),
                p.DecidedAt, p.ExportId is not null))
            .Concat(batches.Select(b => new RecentDecision(null, b.BatchId, null, null, findings.GetValueOrDefault(b.FindingId)?.CheckCode,
                ProposalStatus.Approved, b.Count, null, names.GetValueOrDefault(b.DecidedBy), b.DecidedAt, b.Waiting == 0)))
            .OrderByDescending(d => d.DecidedAt)
            .Take(limit)
            .ToList();
        return TypedResults.Ok(items);
    }
}
