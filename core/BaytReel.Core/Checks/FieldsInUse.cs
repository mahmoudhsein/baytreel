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
