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
    private const RegexOptions FeatureOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    // Use the original listing text as evidence, not the generated/localized title or a guess based on photos.
    private static readonly Regex Furnished = new(@"\bfurnished\b|(?<!\p{L})مفروش(?:ة)?(?!\p{L})", FeatureOptions);
    private static readonly Regex Unfurnished = new(@"\b(?:unfurnished|not\s+(?:fully\s+)?furnished|non[\s-]+furnished|without\s+furniture|no\s+furniture)\b|(?:غير|مش)\s+مفروش(?:ة)?|بدون\s+فرش", FeatureOptions);
    private static readonly Regex PartialFurnishing = new(@"\b(?:semi|partly|partially)[\s-]*furnished\b|مفروش(?:ة)?\s+جزئي(?:ا|ًا)?", FeatureOptions);
    private static readonly Regex UncertainFurnishing = new(@"\b(?:can be|could be|may be|optionally|to be|option to be)\s+(?:fully\s+)?furnished\b|\bfurnished\s+(?:or unfurnished|on request|upon request|option)\b", FeatureOptions);
    private static readonly Regex SeaView = new(@"\bsea[\s-]+views?\b|إطلال(?:ة|ه)\s+(?:على\s+)?(?:ال)?بحر|مطل(?:ة)?\s+على\s+البحر", FeatureOptions);
    private static readonly Regex NoSeaView = new(@"\b(?:no|without)\s+(?:a\s+)?sea[\s-]+views?\b|(?:لا|بدون)\s+إطلال(?:ة|ه)\s+(?:على\s+)?(?:ال)?بحر", FeatureOptions);
    private static readonly Regex UncertainSeaView = new(@"\b(?:potential|possible|future|planned)\s+(?:a\s+)?sea[\s-]+views?\b", FeatureOptions);

    private enum FeatureState { Unknown, Yes, No, Partial }

    private static FeatureState ReadFeature(string source, Regex positive, Regex negative, Regex uncertain, Regex? partial = null)
    {
        if (uncertain.IsMatch(source)) return FeatureState.Unknown;
        var no = negative.IsMatch(source);
        var reduced = negative.Replace(source, " ");
        var partly = partial?.IsMatch(reduced) == true;
        if (partial is not null) reduced = partial.Replace(reduced, " ");
        var yes = positive.IsMatch(reduced);
        // Conflicting source claims should not be turned into a confident answer.
        if ((yes && no) || (partly && (yes || no))) return FeatureState.Unknown;
        return no ? FeatureState.No : partly ? FeatureState.Partial : yes ? FeatureState.Yes : FeatureState.Unknown;
    }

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

        // Direct amenity questions should receive a direct, localized, source-grounded answer.
        var source = string.Join("\n", m.Title, details.Description);
        if (fields?.Contains("furnished") == true)
        {
            lines.Add(ReadFeature(source, Furnished, Unfurnished, UncertainFurnishing, PartialFurnishing) switch
            {
                FeatureState.Yes => locale.Pick("Furnishing: Listed as furnished.", "الفرش: العقار مفروش بحسب الإعلان.", "El fareshe: mafrush 7asab l i3len."),
                FeatureState.No => locale.Pick("Furnishing: Listed as unfurnished.", "الفرش: العقار غير مفروش بحسب الإعلان.", "El fareshe: mesh mafrush 7asab l i3len."),
                FeatureState.Partial => locale.Pick("Furnishing: Listed as partially furnished.", "الفرش: العقار مفروش جزئيًا بحسب الإعلان.", "El fareshe: mafrush joz2iyan 7asab l i3len."),
                _ => locale.Pick("Furnishing: Not confirmed in the listing.", "الفرش: مش مؤكد بالإعلان.", "El fareshe: mesh m2akkad bel i3len."),
            });
        }

        if (fields?.Contains("sea_view") == true)
        {
            lines.Add(ReadFeature(source, SeaView, NoSeaView, UncertainSeaView) switch
            {
                FeatureState.Yes => locale.Pick("Sea view: The listing mentions a sea view.", "الإطلالة: الإعلان بيذكر إطلالة على البحر.", "El etlele: l i3len byezkor etlele 3al ba7er."),
                FeatureState.No => locale.Pick("Sea view: The listing says there is no sea view.", "الإطلالة: الإعلان بيقول ما في إطلالة على البحر.", "El etlele: l i3len by2oul ma fi etlele 3al ba7er."),
                _ => locale.Pick("Sea view: Not confirmed in the listing.", "الإطلالة على البحر: مش مؤكدة بالإعلان.", "El etlele 3al ba7er: mesh m2akkade bel i3len."),
            });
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
        "price", "link", "location", "bedrooms", "bathrooms", "size", "description", "photos", "furnished", "sea_view",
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
