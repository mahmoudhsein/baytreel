using System.Text.Json;
using BaytReel.Core.Checks;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Listings;
using BaytReel.Core.Sources;
using BaytReel.Core.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Core.Features.Listings;

public sealed record ListingSummary(
    Guid Id,
    string? Ref,
    ListingStatus Status,
    string? DealType,
    string? Category,
    string? Title,
    long? PriceAmount,
    string? PriceCurrency,
    string? Location,
    DateTimeOffset LastSeenAt,
    int OpenFindings,
    string? PhotoUrl = null);

public sealed record ListingDetail(
    Guid Id,
    string Vertical,
    string? Ref,
    ListingStatus Status,
    string? DealType,
    string? Category,
    string? Title,
    string? Description,
    long? PriceAmount,
    string? PriceCurrency,
    PricePeriod? PricePeriod,
    string? Location,
    Dictionary<string, JsonElement> Attributes,
    IReadOnlyList<string> PhotoUrls,
    IReadOnlyList<ListingSourceLink> Sources,
    DateTimeOffset FirstSeenAt,
    DateTimeOffset LastSeenAt,
    DateTimeOffset UpdatedAt);

/// <summary>Where a source found the listing: the agency's own page for a website source.</summary>
public sealed record ListingSourceLink(Guid SourceId, string SourceName, ListingSourceKind Kind, string? Url, DateTimeOffset LastSeenAt);

public sealed record ListingVersionResponse(
    Guid Id,
    DateTimeOffset ChangedAt,
    ListingActor ActorType,
    Guid? ActorUserId,
    Guid? SourceId,
    IReadOnlyList<string> ChangedFields,
    JsonElement? Before,
    JsonElement After);

public sealed record ListingPage(IReadOnlyList<ListingSummary> Items, int Total, int Page, int PageSize);

/// <summary>The current agency's listings, read-only (changes come from sources and reviewed proposals).</summary>
public static class ListingEndpoints
{
    public const int MaxPageSize = 100;

    public static IEndpointRouteBuilder MapListingEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/listings").WithTags("Listings").RequireAgency();
        group.MapGet("", List).WithName("ListListings");
        group.MapGet("/{id:guid}", Get).WithName("GetListing");
        group.MapGet("/{id:guid}/versions", Versions).WithName("GetListingVersions");
        return app;
    }

    private static async Task<Results<Ok<ListingPage>, ValidationProblem>> List(
        CoreDbContext db,
        string? status,
        string? @ref,
        string? q,
        string? dealType,
        bool? hasFindings,
        bool? changedInLastSync,
        int page = 1,
        int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        var errors = new Dictionary<string, string[]>();
        ListingStatus parsed = default;
        if (status is not null && (!Enum.TryParse(status.Replace("_", ""), ignoreCase: true, out parsed) || !Enum.IsDefined(parsed)))
        {
            errors["status"] = [ValidationCodes.Unsupported];
        }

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

        var query = db.Set<Listing>().AsNoTracking();
        if (status is not null)
        {
            query = query.Where(l => l.Status == parsed);
        }

        if (ListingStore.NormalizeRef(@ref) is { } reference)
        {
            query = query.Where(l => l.Ref != null && l.Ref.StartsWith(reference));
        }

        if (q?.Trim() is { Length: > 0 } text)
        {
            // One box for REF, title or area: the REF by its normal form (prefix), the words anywhere in the title or area.
            var like = "%" + text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            var normalized = ListingStore.NormalizeRef(text);
            query = query.Where(l =>
                (normalized != null && l.Ref != null && l.Ref.StartsWith(normalized))
                || (l.Title != null && EF.Functions.ILike(l.Title, like))
                || (l.Location != null && EF.Functions.ILike(l.Location, like)));
        }

        if (changedInLastSync == true)
        {
            // Listings the most recent finished sync added or changed (its own versions, written while it ran).
            var last = await db.Set<SyncRun>().AsNoTracking().Where(r => r.FinishedAt != null)
                .OrderByDescending(r => r.StartedAt).Select(r => new { r.SourceId, r.StartedAt, r.FinishedAt }).FirstOrDefaultAsync(cancellationToken);
            if (last is null)
            {
                query = query.Where(l => false);
            }
            else
            {
                var changed = db.ListingVersions
                    .Where(v => v.SourceId == last.SourceId && v.ChangedAt >= last.StartedAt && v.ChangedAt <= last.FinishedAt)
                    .Select(v => v.ListingId);
                query = query.Where(l => changed.Contains(l.Id));
            }
        }

        if (!string.IsNullOrWhiteSpace(dealType))
        {
            query = query.Where(l => l.DealType == dealType);
        }

        if (hasFindings is { } has)
        {
            var withFindings = db.Findings.Where(f => f.Status == FindingStatus.Open).Select(f => f.ListingId);
            query = has ? query.Where(l => withFindings.Contains(l.Id)) : query.Where(l => !withFindings.Contains(l.Id));
        }

        var total = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderByDescending(l => l.UpdatedAt).ThenBy(l => l.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(l => new ListingSummary(l.Id, l.Ref, l.Status, l.DealType, l.Category, l.Title, l.PriceAmount, l.PriceCurrency, l.Location, l.LastSeenAt,
                db.Findings.Count(f => f.ListingId == l.Id && f.Status == FindingStatus.Open),
                l.Photos.OrderBy(p => p.Position).Select(p => p.SourceUrl).FirstOrDefault()))
            .ToListAsync(cancellationToken);
        return TypedResults.Ok(new ListingPage(items, total, page, pageSize));
    }

    private static async Task<Results<Ok<ListingDetail>, ProblemHttpResult>> Get(Guid id, CoreDbContext db, CancellationToken cancellationToken)
    {
        var l = await db.Set<Listing>().AsNoTracking().Include(x => x.Photos).SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (l is null)
        {
            return Problems.NotFound();
        }

        var sources = await (
                from sl in db.Set<SourceListing>().AsNoTracking()
                join s in db.Set<ListingSource>().AsNoTracking() on sl.SourceId equals s.Id
                where sl.ListingId == id
                orderby sl.LastSeenAt descending
                select new ListingSourceLink(s.Id, s.Name, s.Kind, sl.SourceUrl, sl.LastSeenAt))
            .ToListAsync(cancellationToken);

        return TypedResults.Ok(new ListingDetail(
            l.Id, l.Vertical, l.Ref, l.Status, l.DealType, l.Category, l.Title, l.Description, l.PriceAmount, l.PriceCurrency,
            l.PricePeriod, l.Location, l.Attributes, l.Photos.OrderBy(p => p.Position).Select(p => p.SourceUrl).ToList(),
            sources, l.FirstSeenAt, l.LastSeenAt, l.UpdatedAt));
    }

    private static async Task<Results<Ok<List<ListingVersionResponse>>, ProblemHttpResult>> Versions(Guid id, CoreDbContext db, CancellationToken cancellationToken)
    {
        if (!await db.Set<Listing>().AnyAsync(l => l.Id == id, cancellationToken))
        {
            return Problems.NotFound();
        }

        var versions = await db.Set<ListingVersion>().AsNoTracking()
            .Where(v => v.ListingId == id)
            .OrderByDescending(v => v.ChangedAt).ThenByDescending(v => v.Id)
            .Take(200)
            .ToListAsync(cancellationToken);
        return TypedResults.Ok(versions
            .Select(v => new ListingVersionResponse(v.Id, v.ChangedAt, v.ActorType, v.ActorUserId, v.SourceId, v.ChangedFields,
                v.Before?.RootElement.Clone(), v.After.RootElement.Clone()))
            .ToList());
    }
}
