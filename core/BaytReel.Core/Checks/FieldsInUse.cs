using BaytReel.Core.Listings;

namespace BaytReel.Core.Checks;

/// <summary>
/// The optional fields an agency's listings actually use ("attributes.floor", "photos"): a field no listing has is one
/// the agency's source doesn't carry (its website has no Floor or Parking field), so checks don't ask to fill it in.
/// Core fields (title, price, deal type, ...) are always checked.
/// </summary>
public static class FieldsInUse
{
    public const string Photos = "photos";

    public static HashSet<string> Of(IEnumerable<Listing> listings) =>
        Of(listings.Select(l => ((IEnumerable<string>)l.Attributes.Keys, l.Photos.Count > 0)));

    public static HashSet<string> Of(IEnumerable<(IEnumerable<string> AttributeNames, bool HasPhotos)> listings)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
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

    /// <summary>Whether a check may ask for this field: core fields always, optional ones only when some listing has them.</summary>
    public static bool Covers(IReadOnlySet<string> inUse, string field) =>
        !(field.StartsWith("attributes.", StringComparison.Ordinal) || field == Photos) || inUse.Contains(field);
}
