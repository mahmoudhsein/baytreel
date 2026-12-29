using System.Text.Json;
using BaytReel.Core.Listings;
using BaytReel.Core.Sources;

namespace BaytReel.Core.Checks;

/// <summary>
/// The optional fields an agency's listings can have ("attributes.floor", "photos"), so checks ask to fill in only
/// those: the fields some listing of the agency has, plus, for a website whose reader map knows its search filters
/// (<see cref="ReaderMapDetector.SearchFieldsKey"/>), the filters its reader can read. A listing without a floor drops
/// out of a visitor's Floor search, so a floor is asked for even when no listing has one yet; a detail the site
/// neither shows nor lets visitors search by (a view, on a site without one) isn't. Core fields (title, price, deal
/// type, ...) are always checked.
/// </summary>
public static class FieldsInUse
{
    public const string Photos = "photos";

    public static HashSet<string> Of(IEnumerable<Listing> listings, IEnumerable<ListingSource>? sources = null) =>
        Of(listings.Select(l => ((IEnumerable<string>)l.Attributes.Keys, l.Photos.Count > 0)), sources);

    public static HashSet<string> Of(IEnumerable<(IEnumerable<string> AttributeNames, bool HasPhotos)> listings, IEnumerable<ListingSource>? sources = null)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in sources ?? [])
        {
            if (SiteFields(source) is { } fields)
            {
                used.UnionWith(fields);
            }
        }

        foreach (var (names, photos) in listings)
        {
            foreach (var name in names)
            {
                used.Add("attributes." + name);
            }

            if (photos)
            {
                used.Add(Photos);
            }
        }

        return used;
    }

    // Source mappings are authoritative: an empty attribute map really means no structured attributes.
    // For files and older sources without a reader map, learn only from that source's populated fields.
    private static readonly string[] StandardCore = ["title", "deal_type", "category", "price_amount", "location", "description", "ref"];
    private static readonly Dictionary<string, string> CoreNames = new(StringComparer.Ordinal)
    {
        ["title"] = "title", ["dealType"] = "deal_type", ["category"] = "category",
        ["price"] = "price_amount", ["location"] = "location", ["description"] = "description",
        ["ref"] = "ref", ["photos"] = Photos,
    };

    /// <summary>Correctable fields for each listing, scoped to the source supplying its current data.</summary>
    public static IReadOnlyDictionary<Guid, IReadOnlySet<string>> ForListings(
        IReadOnlyList<Listing> listings, IReadOnlyList<ListingSource> sources, IReadOnlyList<SourceListing> links)
    {
        var sourceById = sources.ToDictionary(s => s.Id);
        var sourceFor = links.Where(l => sourceById.ContainsKey(l.SourceId))
            .GroupBy(l => l.ListingId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(l => l.LastSeenAt).ThenBy(l => l.SourceId).First().SourceId);
        var bySource = listings.Where(l => sourceFor.ContainsKey(l.Id)).ToLookup(l => sourceFor[l.Id]);
        var catalog = sources.ToDictionary(s => s.Id, s => MappedFields(s) ?? ObservedFields(bySource[s.Id]));
        // Unlinked/manual records may learn from other manual records of the same vertical, never from synced sources.
        var manual = listings.Where(l => !sourceFor.ContainsKey(l.Id)).GroupBy(l => l.Vertical)
            .ToDictionary(g => g.Key, g => ObservedFields(g));
        return listings.ToDictionary(l => l.Id, l => (IReadOnlySet<string>)(sourceFor.TryGetValue(l.Id, out var source)
            ? catalog[source] : manual[l.Vertical]));
    }

    private static HashSet<string> ObservedFields(IEnumerable<Listing> listings)
    {
        var fields = new HashSet<string>(StandardCore, StringComparer.Ordinal);
        foreach (var listing in listings)
        {
            foreach (var (name, value) in listing.Attributes)
            {
                if (MissingInformation.HasValue(value))
                {
                    fields.Add("attributes." + name);
                }
            }

            if (listing.Photos.Count > 0)
            {
                fields.Add(Photos);
            }
        }

        return fields;
    }

    private static HashSet<string>? MappedFields(ListingSource source)
    {
        if (source.Kind is not (ListingSourceKind.Website or ListingSourceKind.Api))
        {
            return null;
        }

        var coreMaps = new[] { "fields", "cardFields", "detailFields" }
            .Select(key => source.Config.GetValueOrDefault(key))
            .Where(value => value.ValueKind == JsonValueKind.Object).ToList();
        var attributes = source.Config.GetValueOrDefault("attributes");
        if (coreMaps.Count == 0 && attributes.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var readerKey = source.Kind == ListingSourceKind.Website ? "selector" : "path";
        var core = coreMaps.SelectMany(map => map.EnumerateObject()).ToList();
        var fields = new HashSet<string>(StringComparer.Ordinal);
        if (coreMaps.Count == 0)
        {
            fields.UnionWith(StandardCore);
        }

        foreach (var entry in core)
        {
            if (Reader(entry.Value, readerKey) is not null && CoreNames.TryGetValue(entry.Name, out var name))
            {
                fields.Add(name);
            }
        }

        // A regex extracting a feature from the title/description is not a separate editable website field.
        var freeTextReaders = core.Where(p => p.Name is "title" or "description")
            .Select(p => Reader(p.Value, readerKey)).OfType<string>().ToHashSet(StringComparer.Ordinal);
        if (attributes.ValueKind == JsonValueKind.Object)
        {
            foreach (var entry in attributes.EnumerateObject())
            {
                if (Reader(entry.Value, readerKey) is { } reader && !freeTextReaders.Contains(reader))
                {
                    fields.Add("attributes." + entry.Name);
                }
            }
        }

        return fields;
    }

    private static string? Reader(JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var reader)
        && reader.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(reader.GetString())
            ? reader.GetString()!.Trim() : null;

    /// <summary>
    /// A website's searchable details that its reader can read, plus photos when it reads them; null when the source
    /// doesn't know its search filters (another kind of source, or a site without a search form).
    /// </summary>
    public static HashSet<string>? SiteFields(ListingSource source)
    {
        if (source.Kind != ListingSourceKind.Website
            || !source.Config.TryGetValue(ReaderMapDetector.SearchFieldsKey, out var search) || search.ValueKind != JsonValueKind.Array
            || !source.Config.TryGetValue("attributes", out var read) || read.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var readable = read.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        var fields = search.EnumerateArray()
            .Where(n => n.ValueKind == JsonValueKind.String && readable.Contains(n.GetString()!))
            .Select(n => "attributes." + n.GetString())
            .ToHashSet(StringComparer.Ordinal);
        if (source.Config.TryGetValue("fields", out var core) && core.ValueKind == JsonValueKind.Object && core.TryGetProperty("photos", out _))
        {
            fields.Add(Photos);
        }

        return fields;
    }

    /// <summary>Whether a check may ask for this field: core fields always, optional ones only when in the set.</summary>
    public static bool Covers(IReadOnlySet<string> inUse, string field) =>
        !(field.StartsWith("attributes.", StringComparison.Ordinal) || field == Photos) || inUse.Contains(field);
}
