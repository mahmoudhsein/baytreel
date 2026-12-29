using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Listings;
using BaytReel.Core.Products;
using BaytReel.Core.Web;
using BaytReel.Fix.Data;
using BaytReel.Fix.Exports;
using BaytReel.Fix.Proposals;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Fix.Verification;

/// <summary>
/// Exported fixes against what the site shows: <c>NotCheckedYet</c> were exported after the last sync;
/// <c>CheckedAt</c> is when a sync last checked any of them.
/// </summary>
public sealed record VerificationSummary(int Exported, int Live, int NotLive, int CannotCheck, int NotCheckedYet, DateTimeOffset? CheckedAt);

/// <summary>One exported fix and what the last sync found; <c>CurrentValue</c> is the listing's value now.</summary>
public sealed record VerifiedFix(
    Guid FindingId,
    Guid ListingId,
    string? ListingRef,
    string? ListingUrl,
    string? CheckCode,
    string? Field,
    string? OldValue,
    string? NewValue,
    string? CurrentValue,
    LiveCheck? LiveCheck,
    DateTimeOffset ExportedAt,
    DateTimeOffset? AppliedAt);

public sealed record VerificationResponse(VerificationSummary Summary, IReadOnlyList<VerifiedFix> Items);

/// <summary>Verification (architecture §5, step 6): which exported fixes the agency's site shows yet. Everyone in the agency reads it.</summary>
public static class VerificationEndpoints
{
    public const int MaxItems = 200;

    public static IEndpointRouteBuilder MapVerificationEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/fix").WithTags("Fix").RequireAgency().RequireProduct(Product.Fix);
        group.MapGet("/verification", List).WithName("FixVerification");
        return app;
    }

    // A claimed proposal is locked while its export is being built, but has not yet been delivered.
    internal static IQueryable<Proposal> ReadyExported(FixDbContext fix) =>
        fix.Proposals.Where(p => p.ExportId != null && p.Status != ProposalStatus.Rejected
            && fix.Exports.Any(e => e.Id == p.ExportId && e.Status == FixExportStatus.Ready));

    private static IQueryable<Proposal> Exported(FixDbContext fix) => ReadyExported(fix).AsNoTracking();

    public static async Task<VerificationSummary> SummaryAsync(FixDbContext fix, CancellationToken cancellationToken)
    {
        var counts = await Exported(fix)
            .GroupBy(p => p.LiveCheck)
            .Select(g => new { LiveCheck = g.Key, Count = g.Count(), CheckedAt = g.Max(p => p.VerifiedAt) })
            .ToListAsync(cancellationToken);
        int Count(LiveCheck? check) => counts.Where(c => c.LiveCheck == check).Sum(c => c.Count);
        return new VerificationSummary(
            counts.Sum(c => c.Count),
            Count(LiveCheck.Live),
            Count(LiveCheck.NotLive),
            Count(LiveCheck.CannotCheck),
            Count(null),
            counts.Max(c => c.CheckedAt));
    }

    /// <param name="status">Which fixes to list: <c>not_live</c> (default, the ones to chase), <c>live</c> or <c>cannot_check</c>.</param>
    private static async Task<Results<Ok<VerificationResponse>, ValidationProblem>> List(
        CoreDbContext core, FixDbContext fix, string? status = null, int limit = 100, CancellationToken cancellationToken = default)
    {
        var errors = new Dictionary<string, string[]>();
        LiveCheck? check = status switch
        {
            null or "" or "not_live" => LiveCheck.NotLive,
            "live" => LiveCheck.Live,
            "cannot_check" => LiveCheck.CannotCheck,
            _ => null,
        };
        if (check is null)
        {
            errors["status"] = [ValidationCodes.Unsupported];
        }

        if (limit is < 1 or > MaxItems)
        {
            errors["limit"] = [ValidationCodes.OutOfRange];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var summary = await SummaryAsync(fix, cancellationToken);
        var rows = await (from p in Exported(fix)
                          join e in fix.Exports.AsNoTracking() on p.ExportId equals e.Id
                          where p.LiveCheck == check
                          orderby e.CompletedAt ?? e.RequestedAt, p.ListingId, p.Id
                          select new { Proposal = p, ExportedAt = e.CompletedAt ?? e.RequestedAt })
            .Take(limit)
            .ToListAsync(cancellationToken);

        var listingIds = rows.Select(r => r.Proposal.ListingId).Distinct().ToList();
        var findingIds = rows.Select(r => r.Proposal.FindingId).ToList();
        var listings = await core.Listings.AsNoTracking().Where(l => listingIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, cancellationToken);
        var urls = (await core.Set<SourceListing>().AsNoTracking()
                .Where(s => listingIds.Contains(s.ListingId) && s.SourceUrl != null)
                .OrderBy(s => s.FirstSeenAt)
                .Select(s => new { s.ListingId, s.SourceUrl })
                .ToListAsync(cancellationToken))
            .GroupBy(s => s.ListingId).ToDictionary(g => g.Key, g => g.First().SourceUrl);
        var codes = await core.Findings.AsNoTracking().Where(f => findingIds.Contains(f.Id))
            .ToDictionaryAsync(f => f.Id, f => f.CheckCode, cancellationToken);

        var items = rows.Select(r =>
        {
            var p = r.Proposal;
            var listing = listings.GetValueOrDefault(p.ListingId);
            string? current = null;
            if (listing is not null && p.Field is not null)
            {
                FixVerifier.TryRead(listing, p.Field, out current);
            }

            return new VerifiedFix(p.FindingId, p.ListingId, listing?.Ref, urls.GetValueOrDefault(p.ListingId), codes.GetValueOrDefault(p.FindingId),
                p.Field, p.OldValue, p.NewValue, current, p.LiveCheck, r.ExportedAt, p.AppliedAt);
        }).ToList();

        return TypedResults.Ok(new VerificationResponse(summary, items));
    }
}
