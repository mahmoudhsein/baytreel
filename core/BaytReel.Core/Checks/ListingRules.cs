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

    /// <summary>Active listings listed longer ago than this ask a person to verify availability.</summary>
    public int OutdatedAfterDays { get; set; } = 180;

    /// <summary>A first photo shared by at least this many listings is a template image, not the property.</summary>
    public int SharedCoverMinListings { get; set; } = 5;

    /// <summary>Price per size unit outside median ± k × MAD of its group is an outlier.</summary>
    public double OutlierMadFactor { get; set; } = 4;

    /// <summary>Groups smaller than this give no statistics.</summary>
    public int MinGroupSize { get; set; } = 8;
}

/// <summary>Agency-wide facts the rules need, computed once per run from all the agency's listings.</summary>
public sealed class CheckContext
{
    public required DateTimeOffset Now { get; init; }

    public required CheckOptions Options { get; init; }

    /// <summary>Active listings per normalized REF.</summary>
    public required IReadOnlyDictionary<string, IReadOnlyList<Guid>> ListingsByRef { get; init; }

    /// <summary>Active listings per normalized first-photo name.</summary>
    public required IReadOnlyDictionary<string, int> CoverPhotoUse { get; init; }

    /// <summary>
    /// Median and scaled MAD of price per size unit (the vertical's <see cref="Verticals.VerticalDefinition.SizeAttribute"/>)
    /// per group key (see <see cref="GroupKey"/>).
    /// </summary>
    public required IReadOnlyDictionary<string, (double Median, double Mad, int Count)> PricePerSize { get; init; }

    /// <summary>Price median per group key, for rules without a size.</summary>
    public required IReadOnlyDictionary<string, (double Median, int Count)> Prices { get; init; }

    /// <summary>Location, category and deal type: the comparison group of a listing.</summary>
    public static string GroupKey(Listing listing) =>
        $"{listing.Location?.ToLowerInvariant()}|{listing.Category?.ToLowerInvariant()}|{listing.DealType}";

    /// <summary>The photo's file name without query or a trailing upload stamp ("cover-01_1712345.jpg" → "cover-01").</summary>
    public static string? CoverKey(Listing listing)
    {
        var url = listing.Photos.OrderBy(p => p.Position).FirstOrDefault()?.SourceUrl;
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return null;
        }

        var name = Path.GetFileNameWithoutExtension(uri.AbsolutePath).ToLowerInvariant();
        var stamp = name.LastIndexOf('_');
        return stamp > 0 && name[(stamp + 1)..].All(char.IsAsciiDigit) ? name[..stamp] : name;
    }
}
