using System.Text.RegularExpressions;

namespace BaytReel.Core.Verticals.RealEstate;

/// <summary>
/// Works out whether a real-estate listing is for sale or for rent from what the source itself says. Nothing here
/// defaults to a value: with no evidence the answer is <c>null</c> (unknown), which a person or a check then settles.
/// </summary>
/// <remarks>
/// Order of trust: the listing's own title (when it says only one of the two), then the source's deal-type field
/// (a tag on a card, an API field), then a price period ("per month"), then the address path ("/for-rent/..."),
/// then the description. A site's tag can be wrong (a card tagged "Rental" over a title "Office for Sale"), so the
/// title wins over it. Recognising these words in incoming text is not a UI language; the lists are fixed.
/// </remarks>
public static partial class RealEstateDealType
{
    public const string Sale = "sale";
    public const string Rent = "rent";

    /// <summary>The deal type the source's evidence points to, or <c>null</c> when it can't tell.</summary>
    /// <param name="field">The source's own deal-type value after the agency's word map ("sale", "rent"); anything else is ignored.</param>
    public static string? Resolve(string? field, string? title, string? description = null, string? priceText = null, Uri? pageUrl = null)
    {
        return PriceMeaning.Deal(title, description)
            ?? (field is Sale or Rent ? field : null)
            ?? FromPricePeriod(priceText)
            ?? FromUrl(pageUrl)
            ?? FromWords(description);
    }

    /// <summary>"for rent" / "للإيجار" gives rent, "for sale" / "للبيع" gives sale; both or neither gives <c>null</c>.</summary>
    public static string? FromWords(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return (SaysSale().IsMatch(text), SaysRent().IsMatch(text)) switch
        {
            (true, false) => Sale,
            (false, true) => Rent,
            _ => null,
        };
    }

    /// <summary>"USD 4,500 per month", "$900 / month", "شهرياً": a recurring price is a rent.</summary>
    public static string? FromPricePeriod(string? priceText) =>
        !string.IsNullOrWhiteSpace(priceText) && RecurringPrice().IsMatch(priceText) ? Rent : null;

    /// <summary>A path such as "/for-rent/apartment/123" or "/rent/..."; the listing id and other words are ignored.</summary>
    public static string? FromUrl(Uri? url)
    {
        if (url is null)
        {
            return null;
        }

        var path = Uri.UnescapeDataString(url.AbsolutePath).Replace('_', '-');
        return (SaleInPath().IsMatch(path), RentInPath().IsMatch(path)) switch
        {
            (true, false) => Sale,
            (false, true) => Rent,
            _ => null,
        };
    }

    [GeneratedRegex(@"\bfor[\s-]+(?:rent|lease)\b|\bto[\s-]+rent\b|\bà\s+louer\b|\b(?:en|à\s+la)\s+location\b|للإيجار|للايجار|للأيجار|للإجار|للتأجير|للتاجير", RegexOptions.IgnoreCase, 1000)]
    private static partial Regex SaysRent();

    [GeneratedRegex(@"\bfor[\s-]+sale\b|\bà\s+vendre\b|للبيع", RegexOptions.IgnoreCase, 1000)]
    private static partial Regex SaysSale();

    [GeneratedRegex(@"(?:/|\bper\s+|\ba\s+|\beach\s+)\s*(?:month|year|yr|mo)\b|\b(?:monthly|yearly|annually)\b|شهري|سنوي|في\s+الشهر|في\s+السنة", RegexOptions.IgnoreCase, 1000)]
    private static partial Regex RecurringPrice();

    [GeneratedRegex(@"(?:^|/)(?:for-)?(?:rent|rental|rentals|lease|to-rent|للايجار|للإيجار)(?:/|$)", RegexOptions.IgnoreCase, 1000)]
    private static partial Regex RentInPath();

    [GeneratedRegex(@"(?:^|/)(?:for-)?(?:sale|buy|for-sale|للبيع)(?:/|$)", RegexOptions.IgnoreCase, 1000)]
    private static partial Regex SaleInPath();
}
