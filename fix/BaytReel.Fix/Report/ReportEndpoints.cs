using BaytReel.Core.Checks;
using BaytReel.Core.Data;
using BaytReel.Core.Listings;
using BaytReel.Core.Products;
using BaytReel.Core.Web;
using BaytReel.Fix.Data;
using BaytReel.Fix.Duplicates;
using BaytReel.Fix.Proposals;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Fix.Report;

/// <summary>
/// The cleanup in numbers. <c>Found</c> counts findings a person had to look at (open or decided; not the ones a later
/// sync resolved by itself); <c>Fixed</c> is approved plus edited; <c>Removals</c> are duplicates to take down.
/// </summary>
public sealed record ReportTotals(
    int ListingsChecked,
    int ListingsWithFindings,
    int Found,
    int Open,
    int Fixed,
    int Kept,
    int Removals,
    int Exported,
    int Live);

/// <summary>One check's line in the report.</summary>
public sealed record ReportCheck(string CheckCode, FindingKind Kind, int Found, int Open, int Fixed, int Kept, int Exported, int Live);

/// <summary>A real before and after from the agency's listings; live ones first.</summary>
public sealed record ReportExample(string? ListingRef, string CheckCode, string Field, string? Before, string? After, bool Live);

public sealed record FixReport(
    DateTimeOffset GeneratedAt,
    DateTimeOffset? FirstDecisionAt,
    DateTimeOffset? LastExportAt,
    ReportTotals Totals,
    IReadOnlyList<ReportCheck> Checks,
    IReadOnlyList<ReportExample> Examples);

/// <summary>
/// The summary report that closes a cleanup (architecture §5, step 6): counts by check from finding to live on the
/// site, and before/after examples. Everyone in the agency reads it; the web app prints it.
/// </summary>
public static class ReportEndpoints
{
    public const int MaxExamples = 6;

    private const int MaxExampleLength = 200;

    private static readonly ListingStatus[] Checked = [ListingStatus.Active, ListingStatus.PossiblyRemoved];

    public static IEndpointRouteBuilder MapReportEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGroup("/api/fix").WithTags("Fix").RequireAgency().RequireProduct(Product.Fix)
            .MapGet("/report", Get).WithName("FixReport");
        return app;
    }

    private static async Task<Ok<FixReport>> Get(CoreDbContext core, FixDbContext fix, TimeProvider time, CancellationToken cancellationToken) =>
        TypedResults.Ok(await BuildAsync(core, fix, time, cancellationToken));

    /// <summary>The report as of now, for the current agency; closing an engagement keeps a copy.</summary>
    public static async Task<FixReport> BuildAsync(CoreDbContext core, FixDbContext fix, TimeProvider time, CancellationToken cancellationToken)
    {
        var findings = core.Findings.AsNoTracking().Where(f => f.Status != FindingStatus.Resolved);
        var found = await findings
            .GroupBy(f => new { f.CheckCode, f.Kind })
            .Select(g => new { g.Key.CheckCode, g.Key.Kind, Found = g.Count(), Open = g.Count(f => f.Status == FindingStatus.Open) })
            .ToListAsync(cancellationToken);
        var listingsChecked = await core.Listings.AsNoTracking().CountAsync(l => Checked.Contains(l.Status), cancellationToken);
        var listingsWithFindings = await findings.Select(f => f.ListingId).Distinct().CountAsync(cancellationToken);

        // Decisions by check: the proposals carry no check code, so they are joined to their findings in memory.
        var proposals = await fix.Proposals.AsNoTracking()
            .Select(p => new { p.FindingId, p.Status, p.Field, Exported = p.ExportId != null, p.LiveCheck, p.DecidedAt })
            .ToListAsync(cancellationToken);
        var findingIds = proposals.Select(p => p.FindingId).ToList();
        var codes = new Dictionary<Guid, (string Code, FindingKind Kind)>();
        foreach (var chunk in findingIds.Chunk(1000))
        {
            foreach (var f in await core.Findings.AsNoTracking().Where(f => chunk.Contains(f.Id))
                         .Select(f => new { f.Id, f.CheckCode, f.Kind }).ToListAsync(cancellationToken))
            {
                codes[f.Id] = (f.CheckCode, f.Kind);
            }
        }

        var decided = proposals.Where(p => codes.ContainsKey(p.FindingId))
            .GroupBy(p => codes[p.FindingId])
            .ToDictionary(g => g.Key, g => new
            {
                Fixed = g.Count(p => p.Status != ProposalStatus.Rejected),
                Kept = g.Count(p => p.Status == ProposalStatus.Rejected),
                Exported = g.Count(p => p.Exported && p.Status != ProposalStatus.Rejected),
                Live = g.Count(p => p.LiveCheck == LiveCheck.Live),
            });

        var checks = found
            .Select(c =>
            {
                var d = decided.GetValueOrDefault((c.CheckCode, c.Kind));
                return new ReportCheck(c.CheckCode, c.Kind, c.Found, c.Open, d?.Fixed ?? 0, d?.Kept ?? 0, d?.Exported ?? 0, d?.Live ?? 0);
            })
            .OrderByDescending(c => c.Found).ThenBy(c => c.CheckCode, StringComparer.Ordinal).ThenBy(c => c.Kind)
            .ToList();

        var totals = new ReportTotals(
            listingsChecked,
            listingsWithFindings,
            checks.Sum(c => c.Found),
            checks.Sum(c => c.Open),
            checks.Sum(c => c.Fixed),
            checks.Sum(c => c.Kept),
            proposals.Count(p => p.Field == DuplicateEndpoints.StatusField && p.Status != ProposalStatus.Rejected),
            proposals.Count(p => p.Exported && p.Status != ProposalStatus.Rejected),
            proposals.Count(p => p.LiveCheck == LiveCheck.Live));

        var lastExport = await fix.Exports.AsNoTracking().MaxAsync(e => (DateTimeOffset?)e.RequestedAt, cancellationToken);
        return new FixReport(
            time.GetUtcNow(),
            proposals.Count == 0 ? null : proposals.Min(p => p.DecidedAt),
            lastExport,
            totals,
            checks,
            await ExamplesAsync(core, fix, cancellationToken));
    }

    /// <summary>One example per check, from fixes with a value to show: live first, then exported, then approved.</summary>
    private static async Task<List<ReportExample>> ExamplesAsync(CoreDbContext core, FixDbContext fix, CancellationToken cancellationToken)
    {
        var candidates = await fix.Proposals.AsNoTracking()
            .Where(p => p.Status != ProposalStatus.Rejected && p.Field != null && p.Field != DuplicateEndpoints.StatusField
                        && p.NewValue != null && p.NewValue != "" && p.OldValue != null)
            .OrderBy(p => p.LiveCheck == LiveCheck.Live ? 0 : p.ExportId != null ? 1 : 2).ThenByDescending(p => p.DecidedAt)
            .Take(200)
            .ToListAsync(cancellationToken);
        var findingIds = candidates.Select(p => p.FindingId).ToList();
        var listingIds = candidates.Select(p => p.ListingId).Distinct().ToList();
        var codes = await core.Findings.AsNoTracking().Where(f => findingIds.Contains(f.Id)).ToDictionaryAsync(f => f.Id, f => f.CheckCode, cancellationToken);
        var refs = await core.Listings.AsNoTracking().Where(l => listingIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, l => l.Ref, cancellationToken);

        return candidates
            .Where(p => codes.ContainsKey(p.FindingId) && p.OldValue!.Length <= MaxExampleLength && p.NewValue!.Length <= MaxExampleLength)
            .GroupBy(p => codes[p.FindingId])
            .Select(g => g.First())
            .Take(MaxExamples)
            .Select(p => new ReportExample(refs.GetValueOrDefault(p.ListingId), codes[p.FindingId], p.Field!, p.OldValue, p.NewValue,
                p.LiveCheck == LiveCheck.Live))
            .ToList();
    }
}
