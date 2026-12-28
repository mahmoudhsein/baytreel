using System.Text.RegularExpressions;
using BaytReel.Core.Listings;
using BaytReel.Core.Search;

namespace BaytReel.Assistant.Leads;

/// <summary>
/// The details of one listing as BaytReel tells a lead who asked for more: written by code from the listing's own record,
/// never by the model, so nothing is invented. A fact the record lacks is left out unless explicitly requested.
/// </summary>
public static class ListingDetailsText
{
    private const int DescriptionMax = 500;

    public static string Build(PropertyDetails details, bool arabic) => Build(details, arabic ? ReplyLocale.Arabic : ReplyLocale.English);

    public static string Build(PropertyDetails details, ReplyLocale locale, IReadOnlySet<string>? fields = null)
    {
        bool Wants(string field) => fields is null || fields.Contains(field);
        var arabic = locale == ReplyLocale.Arabic;
        string Format(string value) => arabic ? ReplyLanguage.Isolate(value) : value;
        var m = details.Match;
        var lines = new List<string>();
        // Never copy a raw source-language title into the reply. The same localized property type/deal is used on cards.
        var title = AutoReplies.CardTitle(m, locale) ?? locale.Pick("Property", "عقار", "3a2ar");
        lines.Add(string.IsNullOrWhiteSpace(m.Ref) ? title : $"{Format(m.Ref)}: {title}");
        if (Wants("price") && m.PriceAmount is { } price)
        {
            var period = m.PricePeriod == PricePeriod.Monthly ? locale.Pick(" per month", " شهريًا", " bel shaher") : string.Empty;
            lines.Add($"{locale.Pick("Price", "السعر", "Se3er")}: {Format($"${price:N0}")}{period}");
        }
        else if (fields?.Contains("price") == true)
        {
            lines.Add(locale.Pick("Price: Not provided", "السعر: غير متوفر", "Se3er: mesh mawjoud"));
        }

        if (Wants("location") && !string.IsNullOrWhiteSpace(m.Location))
        {
            lines.Add($"{locale.Pick("Location", "المنطقة", "Manta2a")}: {Format(m.Location)}");
        }

        if (Wants("bedrooms") && m.Bedrooms is { } bedrooms)
        {
            lines.Add($"{locale.Pick("Bedrooms", "غرف النوم", "Ghoraf nom")}: {Format(bedrooms.ToString())}");
        }

        if (Wants("bathrooms") && details.Bathrooms is { } bathrooms)
        {
            lines.Add($"{locale.Pick("Bathrooms", "الحمامات", "7ammamet")}: {Format(bathrooms.ToString())}");
        }

        if (Wants("size") && details.SizeSqm is { } size)
        {
            lines.Add($"{locale.Pick("Size", "المساحة", "Mese7a")}: {Format(size + " m²")}");
        }

        // Source descriptions may be in a different language from the conversation. Do not insert untranslated prose
        // or invent a translation: retain the structured facts and the original property link in every locale.
        if (Wants("description") && !string.IsNullOrWhiteSpace(details.Description) && ReplyLanguage.Matches(locale, details.Description))
        {
            var text = details.Description.Trim();
            var description = text.Length <= DescriptionMax ? text : text[..DescriptionMax].TrimEnd() + "…";
            lines.Add(locale == ReplyLocale.English ? description : locale.Pick("", "الوصف: ", "El wasef: ") + description);
        }

        if (Wants("link") && !string.IsNullOrWhiteSpace(m.ListingUrl))
        {
            lines.Add($"{locale.Pick("Link", "الرابط", "Link")}: {Format(m.ListingUrl)}");
        }
        else if (fields?.Contains("link") == true)
        {
            lines.Add(locale.Pick("Link: Not available", "الرابط: غير متوفر", "Link: mesh mawjoud"));
        }

        return string.Join("\n", lines);
    }
}

/// <summary>Respect the requested detail scope without another model call. Empty fields retain the full legacy summary.</summary>
public sealed record ListingDetailSelection(IReadOnlySet<string>? Fields, bool IncludePhotos)
{
    private static readonly HashSet<string> Supported = new(StringComparer.OrdinalIgnoreCase)
    {
        "price", "link", "location", "bedrooms", "bathrooms", "size", "description", "photos",
    };

    // Explicit negative photo requests must win, even if the model omits the preference.
    private static readonly Regex NoPhotos = new(
        @"\b(?:no|without|don't send|do not send)\s+(?:any\s+)?(?:photos?|pictures?|images?)\b|(?:بلا|بدون|ما تبعت(?:لي)?|ما ترسل(?:لي)?)\s*(?:صور|صوَر)|\b(?:bala|bela|bedoun|bidoun|ma teb3at(?:le|li)?)\s+(?:souwar|suwar|sowar|souar|photos?|pictures?|images?)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static ListingDetailSelection From(UnderstoodRequest request, string pendingText)
    {
        var fields = (request.DetailFields ?? []).Where(Supported.Contains).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // An explicitly selected subset is text-only unless photos are among the requested fields.
        var includePhotos = (fields.Count == 0 || fields.Contains("photos"))
            && request.OmitPhotos != true && !NoPhotos.IsMatch(pendingText);
        return new(fields.Count == 0 ? null : fields, includePhotos);
    }
}
