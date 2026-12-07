namespace BaytReel.Fix.Engagements;

/// <summary>One price band: listings up to <c>UpTo</c> (inclusive; null for the rest) cost <c>PerListingUsd</c> each.</summary>
public sealed class PriceBand
{
    public int? UpTo { get; set; }

    public decimal PerListingUsd { get; set; }
}

/// <summary>
/// The Fix price table (architecture §5, step 1; config <c>Fix:Pricing</c>). The bands are marginal, like tax brackets,
/// so a price never drops when the listing count crosses a band. The defaults are placeholders until the bands are
/// decided (architecture §12, open question 7); the agreed price is always the admin's to set.
/// </summary>
public sealed class FixPricingOptions
{
    public const string SectionName = "Fix:Pricing";

    public List<PriceBand> Bands { get; set; } = [];

    /// <summary>No cleanup costs less than this.</summary>
    public decimal MinimumUsd { get; set; } = 500;

    /// <summary>Quotes round up to a multiple of this.</summary>
    public int RoundToUsd { get; set; } = 10;

    public static readonly IReadOnlyList<PriceBand> DefaultBands =
    [
        new() { UpTo = 1000, PerListingUsd = 1.50m },
        new() { UpTo = 5000, PerListingUsd = 1.00m },
        new() { UpTo = null, PerListingUsd = 0.60m },
    ];

    public IReadOnlyList<PriceBand> EffectiveBands => Bands.Count > 0 ? Bands : DefaultBands;
}

/// <summary>One band's share of a quote.</summary>
public sealed record QuoteLine(int From, int? UpTo, int Listings, decimal PerListingUsd, decimal Usd);

/// <param name="PriceUsd">The quote, rounded and at least the minimum, in whole dollars.</param>
public sealed record FixQuote(int Listings, IReadOnlyList<QuoteLine> Lines, decimal SubtotalUsd, decimal MinimumUsd, int PriceUsd);

public static class FixPricing
{
    public static FixQuote Quote(int listings, FixPricingOptions options)
    {
        var lines = new List<QuoteLine>();
        var from = 0;
        foreach (var band in options.EffectiveBands.OrderBy(b => b.UpTo ?? int.MaxValue))
        {
            if (from >= listings)
            {
                break;
            }

            var top = Math.Min(listings, band.UpTo ?? int.MaxValue);
            var count = top - from;
            if (count <= 0)
            {
                continue;
            }

            lines.Add(new QuoteLine(from + 1, band.UpTo, count, band.PerListingUsd, count * band.PerListingUsd));
            from = top;
        }

        var subtotal = lines.Sum(l => l.Usd);
        var price = Math.Max(subtotal, options.MinimumUsd);
        var round = Math.Max(1, options.RoundToUsd);
        var rounded = (int)(Math.Ceiling(price / round) * round);
        return new FixQuote(listings, lines, subtotal, options.MinimumUsd, rounded);
    }
}
