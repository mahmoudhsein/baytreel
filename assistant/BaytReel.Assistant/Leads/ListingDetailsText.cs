using BaytReel.Core.Listings;
using BaytReel.Core.Search;

namespace BaytReel.Assistant.Leads;

/// <summary>
/// The details of one listing as BaytReel tells a lead who asked for more: written by code from the listing's own record,
/// never by the model, so nothing is invented. A fact the record lacks is left out.
/// </summary>
public static class ListingDetailsText
{
    private const int DescriptionMax = 500;

    public static string Build(PropertyDetails details, bool arabic)
    {
        var m = details.Match;
        var lines = new List<string>();
        lines.Add($"{m.Ref}: {m.Title}".Trim(' ', ':'));
        if (m.PriceAmount is { } price)
        {
            var period = m.PricePeriod == PricePeriod.Monthly ? (arabic ? " شهريًا" : " per month") : string.Empty;
            lines.Add($"{(arabic ? "السعر" : "Price")}: ${price:N0}{period}");
        }

        if (!string.IsNullOrWhiteSpace(m.Location))
        {
            lines.Add($"{(arabic ? "المنطقة" : "Location")}: {m.Location}");
        }

        if (m.Bedrooms is { } bedrooms)
        {
            lines.Add($"{(arabic ? "غرف النوم" : "Bedrooms")}: {bedrooms}");
        }

        if (details.Bathrooms is { } bathrooms)
        {
            lines.Add($"{(arabic ? "الحمامات" : "Bathrooms")}: {bathrooms}");
        }

        if (details.SizeSqm is { } size)
        {
            lines.Add($"{(arabic ? "المساحة" : "Size")}: {size} m²");
        }

        if (!string.IsNullOrWhiteSpace(details.Description))
        {
            var text = details.Description.Trim();
            lines.Add(text.Length <= DescriptionMax ? text : text[..DescriptionMax].TrimEnd() + "…");
        }

        if (!string.IsNullOrWhiteSpace(m.ListingUrl))
        {
            lines.Add($"{(arabic ? "الرابط" : "Link")}: {m.ListingUrl}");
        }

        lines.Add(arabic ? "بتحب نرتب لك زيارة؟ فريقنا جاهز يتواصل معك." : "Would you like to arrange a visit? Our team is happy to follow up.");
        return string.Join("\n", lines);
    }
}
