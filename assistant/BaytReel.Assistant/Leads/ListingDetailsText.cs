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

    public static string Build(PropertyDetails details, bool arabic) => Build(details, arabic ? ReplyLocale.Arabic : ReplyLocale.English);

    public static string Build(PropertyDetails details, ReplyLocale locale)
    {
        var arabic = locale == ReplyLocale.Arabic;
        string Format(string value) => arabic ? ReplyLanguage.Isolate(value) : value;
        var m = details.Match;
        var lines = new List<string>();
        // Never copy a raw source-language title into the reply. The same localized property type/deal is used on cards.
        var title = AutoReplies.CardTitle(m, locale) ?? locale.Pick("Property", "عقار", "3a2ar");
        lines.Add(string.IsNullOrWhiteSpace(m.Ref) ? title : $"{Format(m.Ref)}: {title}");
        if (m.PriceAmount is { } price)
        {
            var period = m.PricePeriod == PricePeriod.Monthly ? locale.Pick(" per month", " شهريًا", " bel shaher") : string.Empty;
            lines.Add($"{locale.Pick("Price", "السعر", "Se3er")}: {Format($"${price:N0}")}{period}");
        }

        if (!string.IsNullOrWhiteSpace(m.Location))
        {
            lines.Add($"{locale.Pick("Location", "المنطقة", "Manta2a")}: {Format(m.Location)}");
        }

        if (m.Bedrooms is { } bedrooms)
        {
            lines.Add($"{locale.Pick("Bedrooms", "غرف النوم", "Ghoraf nom")}: {Format(bedrooms.ToString())}");
        }

        if (details.Bathrooms is { } bathrooms)
        {
            lines.Add($"{locale.Pick("Bathrooms", "الحمامات", "7ammamet")}: {Format(bathrooms.ToString())}");
        }

        if (details.SizeSqm is { } size)
        {
            lines.Add($"{locale.Pick("Size", "المساحة", "Mese7a")}: {Format(size + " m²")}");
        }

        // Source descriptions may be in a different language from the conversation. Do not insert untranslated prose
        // or invent a translation: retain the structured facts and the original property link in every locale.
        if (!string.IsNullOrWhiteSpace(details.Description) && ReplyLanguage.Matches(locale, details.Description))
        {
            var text = details.Description.Trim();
            var description = text.Length <= DescriptionMax ? text : text[..DescriptionMax].TrimEnd() + "…";
            lines.Add(locale == ReplyLocale.English ? description : locale.Pick("", "الوصف: ", "El wasef: ") + description);
        }

        if (!string.IsNullOrWhiteSpace(m.ListingUrl))
        {
            lines.Add($"{locale.Pick("Link", "الرابط", "Link")}: {Format(m.ListingUrl)}");
        }

        return string.Join("\n", lines);
    }
}
