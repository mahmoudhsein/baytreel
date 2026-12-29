using System.Text.Json;
using BaytReel.Core.Listings;

namespace BaytReel.Core.Checks;

/// <summary>What a rule reports; <see cref="CheckRunner"/> turns it into a <see cref="Finding"/>.</summary>
public sealed record FindingDraft(FindingKind Kind, FindingSeverity Severity)
{
    public string? Field { get; init; }

    public string? CurrentValue { get; init; }

    public string? SuggestedValue { get; init; }

    public Dictionary<string, string> Params { get; init; } = [];

    public Dictionary<string, JsonElement> Evidence { get; init; } = [];

    public decimal? Confidence { get; init; }

    /// <summary>Tells apart findings with the same field and suggestion (a near-duplicate's group); part of the fingerprint.</summary>
    public string? Key { get; init; }
}

/// <summary>
/// A deterministic check for one vertical (architecture §4.8): free, instant, explainable. Rules
/// read the listing and the agency-wide <see cref="CheckContext"/>; they never change anything.
/// </summary>
public interface IListingRule
{
    /// <summary>Stable code: "duplicate_ref".</summary>
    string Code { get; }

    /// <summary>Bump when the rule's logic changes.</summary>
    int Version { get; }

    /// <summary>The vertical id it applies to.</summary>
    string Vertical { get; }

    IEnumerable<FindingDraft> Check(Listing listing, CheckContext context);
}

/// <summary>Thresholds; defaults here, overridable per agency later (architecture §4.8).</summary>
public sealed class CheckOptions
{
    public const string SectionName = "Checks";

    /// <summary>A sale below this looks like a rent (or a per-m² or instalment price).</summary>
    public long SaleMinPrice { get; set; } = 15_000;

    /// <summary>A monthly rent above this looks like a sale.</summary>
    public long RentMaxPrice { get; set; } = 15_000;

    /// <summary>A first photo with the same address on at least this many listings warrants a manual check.</summary>
    public int SharedCoverMinListings { get; set; } = 5;

    /// <summary>Price per size unit outside median ± k × MAD of its group is an outlier.</summary>
    public double OutlierMadFactor { get; set; } = 4;

    /// <summary>
    /// ... and only when it is also at least this many times the median, or at most its inverse: a typo (an extra
    /// zero), a price per m² or a yearly rent, not a luxury unit that merely costs more than its neighbours.
    /// </summary>
    public double OutlierMinRatio { get; set; } = 4;

    /// <summary>A title habit shared by at least this share of the agency's listings is its house style, not a mistake.</summary>
    public double HouseStyleShare { get; set; } = 0.5;

    /// <summary>House style is told apart only with at least this many listings.</summary>
    public int HouseStyleMinListings { get; set; } = 10;

    /// <summary>Groups smaller than this give no statistics.</summary>
    public int MinGroupSize { get; set; } = 8;

    /// <summary>Two listings can be the same item when their prices differ by at most this share.</summary>
    public double DuplicatePriceTolerance { get; set; } = 0.10;

    /// <summary>... and their sizes by at most this share.</summary>
    public double DuplicateSizeTolerance { get; set; } = 0.05;

    /// <summary>Larger groups are a pattern (a project's identical units), not duplicates; they are not raised.</summary>
    public int DuplicateMaxGroupSize { get; set; } = 10;
}

/// <summary>Agency-wide facts the rules need, computed once per run from all the agency's listings.</summary>
public sealed class CheckContext
{
    public required DateTimeOffset Now { get; init; }

    public required CheckOptions Options { get; init; }

    /// <summary>Active listings per normalized REF.</summary>
    public required IReadOnlyDictionary<string, IReadOnlyList<Guid>> ListingsByRef { get; init; }

    /// <summary>Active listings per actual first-photo address.</summary>
    public required IReadOnlyDictionary<string, int> CoverPhotoUse { get; init; }

    /// <summary>
    /// Median and scaled MAD of price per size unit (the vertical's <see cref="Verticals.VerticalDefinition.SizeAttribute"/>)
    /// per group key (see <see cref="GroupKey"/>).
    /// </summary>
    public required IReadOnlyDictionary<string, (double Median, double Mad, int Count)> PricePerSize { get; init; }

    /// <summary>Price median per group key, for rules without a size.</summary>
    public required IReadOnlyDictionary<string, (double Median, int Count)> Prices { get; init; }

    /// <summary>Optional fields the agency's listings can have (see <see cref="Checks.FieldsInUse"/>); missing-field checks ask only for these.</summary>
    public IReadOnlySet<string> FieldsInUse { get; init; } = new HashSet<string>();

    /// <summary>Source-specific fields for each listing. Null only for contexts built without source links.</summary>
    public IReadOnlyDictionary<Guid, IReadOnlySet<string>>? FieldsByListing { get; init; }

    /// <summary>The agency's active listings, for rules that look at its habits as a whole.</summary>
    public IReadOnlyList<Listing> Active { get; init; } = [];

    /// <summary>Whether a check may ask for this field to be filled in.</summary>
    public bool Carries(string field) => Checks.FieldsInUse.Covers(FieldsInUse, field);

    public bool Carries(Listing listing, string field) =>
        FieldsByListing is null ? Carries(field) : FieldsByListing.TryGetValue(listing.Id, out var fields) && fields.Contains(field);

    /// <summary>Near-duplicate group of each listing that is in one (see <see cref="NearDuplicates"/>).</summary>
    public IReadOnlyDictionary<Guid, DuplicateGroup> DuplicateGroups { get; init; } = new Dictionary<Guid, DuplicateGroup>();

    /// <summary>
    /// The agency's setting (<c>AgencyProfile.OutdatedAfterMonths</c>): active listings listed longer ago than this
    /// many months ask a person to verify they're still available; 0 turns that off.
    /// </summary>
    public int OutdatedAfterMonths { get; init; } = 6;

    /// <summary>Location, category and deal type: the comparison group of a listing.</summary>
    public static string GroupKey(Listing listing) =>
        $"{listing.Location?.ToLowerInvariant()}|{listing.Category?.ToLowerInvariant()}|{listing.DealType}";

    /// <summary>The actual first-photo address, not a filename shared by unrelated listing folders.</summary>
    public static string? CoverKey(Listing listing) =>
        PhotoKey(listing.Photos.OrderBy(p => p.Position).FirstOrDefault()?.SourceUrl);

    /// <summary>Preserve host, path, case and query (which may identify the image); only ignore a client fragment.</summary>
    public static string? PhotoKey(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? uri.GetComponents(UriComponents.HttpRequestUrl, UriFormat.UriEscaped) : null;

    /// <summary>A filename for conservative rendering exemptions only, never for cross-listing image identity.</summary>
    public static string? PhotoName(string? url)
    {
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return null;
        }

        var name = Path.GetFileNameWithoutExtension(uri.AbsolutePath).ToLowerInvariant();
        var stamp = name.LastIndexOf('_');
        return stamp > 0 && name[(stamp + 1)..].All(char.IsAsciiDigit) ? name[..stamp] : name;
    }
}
