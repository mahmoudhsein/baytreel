using System.Text.RegularExpressions;

namespace BaytReel.Assistant.Leads;

/// <summary>Use the agency's actual property category; recover a specific type from the title only when the category is generic.</summary>
public static class PropertyCardType
{
    // Order matters for compound kinds (e.g. duplex apartment and office building).
    private static readonly (string Pattern, string En, string Ar, string Latin)[] Types =
    [
        (@"\b(?:semi[\s-]*detached|semi[\s-]*detached house)\b", "Semi-detached house", "منزل شبه مستقل", "Bayt semi-detached"),
        (@"\b(?:penthouse)\b|بنتهاوس", "Penthouse", "بنتهاوس", "Penthouse"),
        (@"\bduplex\b|دوبلكس", "Duplex", "دوبلكس", "Duplex"),
        (@"\b(?:townhouse|town house)\b|تاون هاوس", "Townhouse", "تاون هاوس", "Townhouse"),
        (@"\b(?:villa|villas)\b|فيلا", "Villa", "فيلا", "Villa"),
        (@"\b(?:chalet|chalets|cabin)\b|شاليه", "Chalet", "شاليه", "Chalet"),
        (@"\b(?:studio|studios)\b|استوديو|ستوديو", "Studio", "استوديو", "Studio"),
        (@"\b(?:apartment|apartments|flat|flats)\b|شقة|شقق", "Apartment", "شقة", "She2a"),
        (@"\b(?:office|offices)\b|مكتب|مكاتب", "Office", "مكتب", "Maktab"),
        (@"\b(?:workshop|workshops|garage)\b|ورشة|كراج", "Workshop", "ورشة", "Warshe"),
        (@"\b(?:warehouse|warehouses|storage)\b|مستودع|مخزن", "Warehouse", "مستودع", "Mestawda3"),
        (@"\bshowroom\b|صالة عرض", "Showroom", "صالة عرض", "Showroom"),
        (@"\b(?:shop|shops|store|retail)\b|محل|متجر", "Shop", "محل", "Ma7al"),
        (@"\b(?:land|plot|plots)\b|أرض|ارض", "Land", "أرض", "Ard"),
        (@"\b(?:house|houses|home|detached)\b|منزل|بيت", "House", "منزل", "Bayt"),
        (@"\b(?:building|buildings)\b|مبنى|بناية", "Building", "مبنى", "Mabna"),
        (@"\b(?:factory|industrial unit)\b|مصنع", "Factory", "مصنع", "Masna3"),
        (@"\b(?:restaurant|cafe|café)\b|مطعم|مقهى", "Restaurant", "مطعم", "Mat3am"),
        (@"\b(?:hotel)\b|فندق", "Hotel", "فندق", "Fondo2"),
        (@"\b(?:parking|parking space)\b|موقف", "Parking", "موقف", "Parking"),
    ];

    private static (string Pattern, string En, string Ar, string Latin)? Match(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        foreach (var type in Types)
            if (Regex.IsMatch(text, type.Pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return type;
        return null;
    }

    public static string Label(string? category, string? title, ReplyLocale locale)
    {
        category = category?.Trim();
        var type = Match(category);
        // The title's leading description may specify the type even when a portal categorizes it simply as Commercial/Other.
        if (type is null && !string.IsNullOrWhiteSpace(title))
        {
            var leading = Regex.Split(title.Trim(), @"\s+(?:for\s+(?:sale|rent)|in|at|near|with)\b|\s*[|/]\s*|\s+-\s+", RegexOptions.IgnoreCase)[0];
            type = Match(leading);
        }
        if (type is { } kind) return locale.Pick(kind.En, kind.Ar, kind.Latin);
        if (category is not null && Regex.IsMatch(category, @"\bcommercial\b|تجاري", RegexOptions.IgnoreCase))
            return locale.Pick("Commercial property", "عقار تجاري", "3a2ar tijare");
        if (category is not null && Regex.IsMatch(category, @"\bresidential\b|سكني", RegexOptions.IgnoreCase))
            return locale.Pick("Residential property", "عقار سكني", "3a2ar sakane");
        if (!string.IsNullOrWhiteSpace(category) && !Regex.IsMatch(category, @"^(?:other|property|unknown|real estate|عقار|أخرى)$", RegexOptions.IgnoreCase)
            && (locale == ReplyLocale.Arabic ? AutoReplies.IsArabic(category) : !ReplyLanguage.HasArabic(category)))
            return category; // Keep a source category only in a compatible script; otherwise use a localized generic label.
        return locale.Pick("Property", "عقار", "3a2ar");
    }
}
