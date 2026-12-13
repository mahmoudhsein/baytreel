using System.Globalization;
using System.Text.RegularExpressions;
using BaytReel.Core.Listings;

namespace BaytReel.Core.Verticals.RealEstate;

/// <summary>
/// What a listing's own words say about its price, read before any check decides a price or deal type is wrong:
/// "For Rent: $90,000 / year + 1 Month Commission" explains a stored $7,500 (a month of it) and a rent, so no check
/// may call that figure a price per m² or a sale. English and Arabic; the lists are fixed, the text is data only.
/// </summary>
public static partial class PriceMeaning
{
    /// <summary>
    /// The deal the listing's words state: its title first, then a heading at the start of its description
    /// ("For Rent: ..."). <c>null</c> when they don't say, or say both.
    /// </summary>
    public static string? Deal(string? title, string? description)
    {
        if (RealEstateDealType.FromWords(title) is { } fromTitle)
        {
            return fromTitle;
        }

        var lead = description?.TrimStart();
        return lead is { Length: > 0 } && Heading().Match(lead) is { Success: true } m
            ? RealEstateDealType.FromWords(m.Value)
            : null;
    }

    /// <summary>
    /// Whether the text states a price with a period (a year, a month) that the stored price matches: the same
    /// figure, or a year's figure with the stored price a twelfth of it, or a month's figure with the stored price twelve times it.
    /// </summary>
    public static bool StatesThePrice(Listing l)
    {
        if (l.PriceAmount is not { } price || price <= 0)
        {
            return false;
        }

        var text = $"{l.Title}\n{l.Description}";
        foreach (Match m in Amount().Matches(text))
        {
            var digits = new string(m.Groups["n"].Value.Where(char.IsAsciiDigit).ToArray());
            if (!long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var amount) || amount <= 0)
            {
                continue;
            }

            var yearly = m.Groups["year"].Success;
            if (Near(price, amount) || (yearly ? Near(price * 12, amount) : Near(price, amount * 12)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool Near(long a, long b) => Math.Abs(a - b) <= Math.Max(1, b * 0.02);

    [GeneratedRegex(@"^\W*(?:for\s+(?:rent|sale|lease)\b|للإيجار|للايجار|للأيجار|للبيع|à\s+louer|à\s+vendre)", RegexOptions.IgnoreCase, 1000)]
    private static partial Regex Heading();

    // "$90,000 / year", "90,000 USD per year", "7500$ monthly", "٩٠٠٠٠ دولار سنويا": an amount with its period right after.
    [GeneratedRegex(@"(?<n>\d{1,3}(?:[,. ]\d{3})+|\d{3,})\s*(?:\$|usd|dollars?|دولار)?\s*(?:/|per\s+|a\s+|each\s+|every\s+)?\s*(?:(?<year>year(?:ly)?|yr|annum|annual(?:ly)?|سنة|سنوي(?:ا|اً)?)|(?<month>month(?:ly)?|mo\b|شهر|شهري(?:ا|اً)?))", RegexOptions.IgnoreCase, 1000)]
    private static partial Regex Amount();
}
