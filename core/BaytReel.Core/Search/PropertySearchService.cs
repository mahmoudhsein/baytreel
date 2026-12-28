using System.Text.Json;
using BaytReel.Core.Data;
using BaytReel.Core.Listings;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Core.Search;

/// <summary>What someone is looking for. Anything left null is not filtered on.</summary>
/// <param name="DealType">"sale" or "rent".</param>
/// <param name="Category">The kind of property as the agency writes it ("Apartment"); matched whole, ignoring case.</param>
/// <param name="Area">A location component ("Achrafieh"), optionally qualified by another component ("Hamra, Beirut").</param>
/// <param name="MaxPrice">Whole US dollars, the most the lead will pay.</param>
/// <param name="Bedrooms">Exactly this many bedrooms, or at least this many when <paramref name="BedroomsMax"/> is set.</param>
/// <param name="BedroomsMax">The most bedrooms accepted, for a range ("2 or 3").</param>
public sealed record PropertySearchQuery(string? DealType, string? Category, string? Area, long? MaxPrice, int? Bedrooms, int Take = 3, int? BedroomsMax = null,
    Guid[]? ExcludedListingIds = null, string[]? ExcludedReferences = null);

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
    string? ListingUrl,
    int? SizeSqm = null);

/// <summary>One listing's own record as a lead may be told it: nothing is added to what the agency's data holds.</summary>
public sealed record PropertyDetails(PropertyMatch Match, string? Description, int? Bathrooms, int? SizeSqm, IReadOnlyList<string> PhotoUrls);

/// <summary>
/// Finds an agency's active listings that fit a request (architecture §7.3). Plain filters, no AI: what is available
/// and what it costs always comes from the agency's own data. Spelling variants and meaning-based matching come later.
/// </summary>
public interface IPropertySearchService
{
    Task<IReadOnlyList<PropertyMatch>> SearchAsync(PropertySearchQuery query, CancellationToken cancellationToken);

    /// <summary>The given listings as matches, in the order given; listings that are gone or no longer active are left out.</summary>
    Task<IReadOnlyList<PropertyMatch>> GetAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken);

    /// <summary>The full record of one active listing, with up to <paramref name="maxPhotos"/> photo links; null when it is gone.</summary>
    Task<PropertyDetails?> GetDetailsAsync(Guid id, int maxPhotos, CancellationToken cancellationToken);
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

        // Page through the remaining inventory, not merely the first MaxTake results. Keep the exclusions in SQL.
        if (query.ExcludedListingIds is { Length: > 0 } excludedIds)
            listings = listings.Where(l => !excludedIds.Contains(l.Id));
        if (query.ExcludedReferences is { Length: > 0 } excludedRefs)
            listings = listings.Where(l => l.Ref == null || !excludedRefs.Contains(l.Ref.Replace("-", "").Trim().ToUpper()));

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
            // Match complete location components, not arbitrary substrings or marketing titles. For example, Hamra
            // must not match Qornet El Hamra, Metn, or a title saying "near Hamra". A district qualifier must also match.
            var components = area.Split([',', ';', '/', '|'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (components.Length == 0)
            {
                return [];
            }

            foreach (var component in components)
            {
                var pattern = AreaComponentPattern(component);
                listings = listings.Where(l => l.Location != null
                    && System.Text.RegularExpressions.Regex.IsMatch(l.Location, pattern, System.Text.RegularExpressions.RegexOptions.IgnoreCase));
            }
        }

        if (query.MaxPrice is { } max)
        {
            // A listing without a price can't be said to fit a budget.
            listings = listings.Where(l => l.PriceAmount != null && l.PriceAmount <= max);
        }

        var found = await ProjectAsync(listings.OrderBy(l => l.PriceAmount).ThenByDescending(l => l.UpdatedAt).ThenBy(l => l.Id).Take(Candidates), cancellationToken);

        // The bedroom count lives in the listing's attribute bag, so it is checked here, not in SQL.
        return found
            .Where(m => query.Bedrooms is null || (m.Bedrooms is { } beds && beds >= query.Bedrooms && beds <= (query.BedroomsMax ?? query.Bedrooms)))
            .Take(take)
            .ToList();
    }

    public async Task<IReadOnlyList<PropertyMatch>> GetAsync(IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
    {
        var found = await ProjectAsync(db.Listings.AsNoTracking().Where(l => l.Status == ListingStatus.Active && ids.Contains(l.Id)), cancellationToken);
        return ids.Select(id => found.FirstOrDefault(m => m.Id == id)).OfType<PropertyMatch>().ToList();
    }

    public async Task<PropertyDetails?> GetDetailsAsync(Guid id, int maxPhotos, CancellationToken cancellationToken)
    {
        var match = (await GetAsync([id], cancellationToken)).FirstOrDefault();
        if (match is null)
        {
            return null;
        }

        var listing = await db.Listings.AsNoTracking().Where(l => l.Id == id).Select(l => new { l.Description, l.Attributes }).SingleAsync(cancellationToken);
        var photos = await db.Set<ListingPhoto>().AsNoTracking().Where(p => p.ListingId == id).OrderBy(p => p.Position)
            .Select(p => p.SourceUrl).Take(Math.Clamp(maxPhotos, 0, 10)).ToListAsync(cancellationToken);
        return new PropertyDetails(match, listing.Description, IntAttribute(listing.Attributes, "bathrooms"), IntAttribute(listing.Attributes, "size_sqm"), photos);
    }

    private static int? IntAttribute(Dictionary<string, JsonElement> attributes, string name) =>
        attributes.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n) ? n : null;

    private async Task<List<PropertyMatch>> ProjectAsync(IQueryable<Listing> listings, CancellationToken cancellationToken)
    {
        var rows = await listings
            .Select(l => new
            {
                Listing = l,
                Photo = l.Photos.OrderBy(p => p.Position).Select(p => p.SourceUrl).FirstOrDefault(),
                Url = db.SourceListings.Where(s => s.ListingId == l.Id && s.SourceUrl != null).OrderBy(s => s.FirstSeenAt).Select(s => s.SourceUrl).FirstOrDefault(),
            })
            .ToListAsync(cancellationToken);
        return rows.Select(r => new PropertyMatch(
                r.Listing.Id, r.Listing.Ref, r.Listing.Title, r.Listing.DealType, r.Listing.Category, r.Listing.Location,
                r.Listing.PriceAmount, r.Listing.PriceCurrency, r.Listing.PricePeriod, BedroomsOf(r.Listing), r.Photo, r.Url, IntAttribute(r.Listing.Attributes, "size_sqm")))
            .ToList();
    }

    private static int? BedroomsOf(Listing listing) =>
        listing.Attributes.TryGetValue("bedrooms", out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n) ? n : null;

    /// <summary>
    /// A PostgreSQL-compatible anchored location pattern. Keep the existing spelling variants and flexible spaces/hyphens,
    /// but require component boundaries. A space in a compound query may also be a comma in the stored location
    /// ("Hamra Beirut" / "Hamra, Beirut").
    /// </summary>
    private static string AreaComponentPattern(string area)
    {
        var stem = AreaStem(area);
        var suffix = stem.Length < area.Trim().Length ? "[heyia]{0,4}" : "";
        var alternatives = AreaSpellings(area).Select(v => string.Join("[[:space:],-]*",
            v.Split([' ', '-'], StringSplitOptions.RemoveEmptyEntries)
                .Select(word => string.Join("[ -]?", word.Select(c => System.Text.RegularExpressions.Regex.Escape(c.ToString()))))) + suffix);
        const string separator = "(?:[,;/|]|[[:space:]]+-[[:space:]]+)";
        return "(?:^|" + separator + ")[[:space:]]*(?:" + string.Join("|", alternatives)
            + ")[[:space:]]*(?:$|" + separator + ")";
    }

    private static string AreaStem(string area)
    {
        var stem = area.Trim().ToLowerInvariant();
        while (stem.Length > 4 && "heyia".Contains(stem[^1]))
        {
            stem = stem[..^1];
        }
        return stem;
    }

    /// <summary>
    /// Spellings of one place name that also match its common spellings: "Dbaye", "Dbayeh" and "Dbaie" find each other
    /// (the ending is dropped), and sh/ch and k/c are interchangeable ("Ashrafieh", "Achrafieh").
    /// </summary>
    public static IReadOnlyList<string> AreaSpellings(string area)
    {
        var stem = AreaStem(area);

        var variants = new HashSet<string> { stem };
        foreach (var (a, b) in new[] { ("ch", "sh"), ("sh", "ch"), ("k", "c"), ("c", "k"), ("y", "i"), ("i", "y"), ("kh", "ch"), ("ch", "kh"), ("kh", "h"), ("ou", "u"), ("u", "ou"), ("o", "u"), ("u", "o"), ("ph", "f") })
        {
            variants.UnionWith(variants.Where(v => v.Contains(a)).Select(v => v.Replace(a, b)).ToList());
        }

        return variants.Take(32).ToList();
    }

    /// <summary>Makes the text match literally inside an ILIKE pattern.</summary>
    private static string Escape(string text) => text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}
