using System.Text.Json;
using BaytReel.Core.Data;
using BaytReel.Core.Listings;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Core.Search;

/// <summary>What someone is looking for. Anything left null is not filtered on.</summary>
/// <param name="DealType">"sale" or "rent".</param>
/// <param name="Category">The kind of property as the agency writes it ("Apartment"); matched whole, ignoring case.</param>
/// <param name="Area">Words from the location ("Achrafieh"); matched anywhere in the listing's location or title.</param>
/// <param name="MaxPrice">Whole US dollars, the most the lead will pay.</param>
/// <param name="Bedrooms">Exactly this many bedrooms.</param>
public sealed record PropertySearchQuery(string? DealType, string? Category, string? Area, long? MaxPrice, int? Bedrooms, int Take = 3);

/// <param name="PhotoUrl">The first photo, where the agency's source shows it.</param>
/// <param name="ListingUrl">The listing's page on the agency's own website, when a source has it.</param>
public sealed record PropertyMatch(
    Guid Id,
    string? Ref,
    string? Title,
    string? DealType,
    string? Category,
    string? Location,
    long? PriceAmount,
    string? PriceCurrency,
    PricePeriod? PricePeriod,
    int? Bedrooms,
    string? PhotoUrl,
    string? ListingUrl);

/// <summary>
/// Finds an agency's active listings that fit a request (architecture §7.3). Plain filters, no AI: what is available
/// and what it costs always comes from the agency's own data. Spelling variants and meaning-based matching come later.
/// </summary>
public interface IPropertySearchService
{
    Task<IReadOnlyList<PropertyMatch>> SearchAsync(PropertySearchQuery query, CancellationToken cancellationToken);
}

public sealed class PropertySearchService(CoreDbContext db) : IPropertySearchService
{
    public const int MaxTake = 10;

    /// <summary>Listings read from the database before the in-memory bedroom filter.</summary>
    private const int Candidates = 500;

    public async Task<IReadOnlyList<PropertyMatch>> SearchAsync(PropertySearchQuery query, CancellationToken cancellationToken)
    {
        var take = Math.Clamp(query.Take, 1, MaxTake);
        var listings = db.Listings.AsNoTracking().Where(l => l.Status == ListingStatus.Active);

        if (query.DealType?.Trim() is { Length: > 0 } dealType)
        {
            listings = listings.Where(l => l.DealType == dealType);
        }

        if (query.Category?.Trim() is { Length: > 0 } category)
        {
            listings = listings.Where(l => l.Category != null && EF.Functions.ILike(l.Category, Escape(category)));
        }

        if (query.Area?.Trim() is { Length: > 0 } area)
        {
            var like = "%" + Escape(area) + "%";
            listings = listings.Where(l =>
                (l.Location != null && EF.Functions.ILike(l.Location, like)) || (l.Title != null && EF.Functions.ILike(l.Title, like)));
        }

        if (query.MaxPrice is { } max)
        {
            // A listing without a price can't be said to fit a budget.
            listings = listings.Where(l => l.PriceAmount != null && l.PriceAmount <= max);
        }

        var found = await listings
            .OrderBy(l => l.PriceAmount).ThenByDescending(l => l.UpdatedAt).ThenBy(l => l.Id)
            .Take(Candidates)
            .Select(l => new
            {
                Listing = l,
                Photo = l.Photos.OrderBy(p => p.Position).Select(p => p.SourceUrl).FirstOrDefault(),
                Url = db.SourceListings.Where(s => s.ListingId == l.Id && s.SourceUrl != null).OrderBy(s => s.FirstSeenAt).Select(s => s.SourceUrl).FirstOrDefault(),
            })
            .ToListAsync(cancellationToken);

        // The bedroom count lives in the listing's attribute bag, so it is checked here, not in SQL.
        return found
            .Select(f => (f.Listing, f.Photo, f.Url, Bedrooms: BedroomsOf(f.Listing)))
            .Where(f => query.Bedrooms is null || f.Bedrooms == query.Bedrooms)
            .Take(take)
            .Select(f => new PropertyMatch(
                f.Listing.Id, f.Listing.Ref, f.Listing.Title, f.Listing.DealType, f.Listing.Category, f.Listing.Location,
                f.Listing.PriceAmount, f.Listing.PriceCurrency, f.Listing.PricePeriod, f.Bedrooms, f.Photo, f.Url))
            .ToList();
    }

    private static int? BedroomsOf(Listing listing) =>
        listing.Attributes.TryGetValue("bedrooms", out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n) ? n : null;

    /// <summary>Makes the text match literally inside an ILIKE pattern.</summary>
    private static string Escape(string text) => text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}
