using BaytReel.Assistant.Leads;

namespace BaytReel.Assistant.WhatsApp;

/// <summary>A validated selection from a sent card. A null card means the button is stale or cannot be matched to this lead.</summary>
public sealed record CarouselSelection(Guid? CardMessageId, bool Visit);

public static class CarouselActions
{
    // Media-carousel button IDs are limited to 20 characters. The random tail of the message GUID
    // is checked for a unique match among this lead's delivered carousel cards, never across leads.
    public static string Token(Guid id) => id.ToString("N")[16..];

    public static string Id(Guid cardId, bool visit) => (visit ? "brv:" : "brd:") + Token(cardId);

    public static bool TryParse(string? id, out bool visit, out string token)
    {
        visit = id?.StartsWith("brv:", StringComparison.Ordinal) == true;
        token = "";
        if (id is not { Length: 20 } || (!visit && !id.StartsWith("brd:", StringComparison.Ordinal))) return false;
        token = id[4..];
        return token.All(char.IsAsciiHexDigit);
    }

    public static ReplyLocale Locale(string? label) => label switch
    {
        "عرض العقار" => ReplyLocale.Arabic,
        "Shuf l 3a2ar" => ReplyLocale.Arabizi,
        _ => ReplyLocale.English,
    };

    public static string Label(ReplyLocale locale, bool visit) => visit
        ? locale.Pick("Request visit", "طلب زيارة", "Bde ziyara")
        : locale.Pick("View details", "عرض التفاصيل", "Shuf details");

    public static string? Reference(string cardText)
    {
        var line = cardText.Split('\n').Select(l => l.Trim().Trim('\u2068', '\u2069'))
            .LastOrDefault(l => l.StartsWith("REF ", StringComparison.Ordinal));
        return line is null ? null : line[4..].Trim();
    }
}
