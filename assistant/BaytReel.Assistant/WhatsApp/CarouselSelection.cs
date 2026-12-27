using System.Text.Json;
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
        "عرض العقار" or "عرض التفاصيل" or "شوف التفاصيل" => ReplyLocale.Arabic,
        "Shuf l 3a2ar" or "Shuf details" => ReplyLocale.Arabizi,
        _ => ReplyLocale.English,
    };

    public static string Label(ReplyLocale locale, bool visit) => visit
        ? locale.Pick("Request visit", "طلب زيارة", "Bde ziyara")
        : locale.Pick("View details", "عرض التفاصيل", "Shuf details");

    // The provider may expose only the button's visible text, rather than its opaque payload.
    // Keep the actual listing REF in both labels where it fits; otherwise use a code tied to the sent card.
    // This also makes the customer's quoted reply meaningful in WhatsApp and in the agency inbox.
    private static string CompactLabel(ReplyLocale locale, bool visit) => visit
        ? locale.Pick("Visit", "زيارة", "Ziyara")
        : locale.Pick("Details", "تفاصيل", "Details");

    public static string Title(Guid cardId, string? reference, ReplyLocale locale, bool visit)
    {
        var label = Label(locale, visit);
        var compact = CompactLabel(locale, visit);
        if (!string.IsNullOrWhiteSpace(reference) && IsReferenceSuffix(reference))
        {
            if (label.Length + reference.Length + 1 <= 20) return $"{label} {reference}";
            if (compact.Length + reference.Length + 1 <= 20) return $"{compact} {reference}";
        }
        var code = "#" + Token(cardId)[8..].ToUpperInvariant();
        return label.Length + code.Length + 1 <= 20 ? $"{label} {code}" : $"{compact} {code}";
    }

    public static bool TryParseTitle(string? text, out bool visit)
    {
        visit = false;
        if (text is null) return false;
        text = text.Trim();
        if (text.Length > 20) return false;
        foreach (var locale in new[] { ReplyLocale.English, ReplyLocale.Arabic, ReplyLocale.Arabizi })
        {
            foreach (var isVisit in new[] { true, false })
            {
                foreach (var label in new[] { Label(locale, isVisit), CompactLabel(locale, isVisit) })
                {
                    if (!text.StartsWith(label + " ", StringComparison.OrdinalIgnoreCase)) continue;
                    var suffix = text[(label.Length + 1)..];
                    if (!IsReferenceSuffix(suffix) && !(suffix.Length == 9 && suffix[0] == '#' && suffix[1..].All(char.IsAsciiHexDigit))) continue;
                    visit = isVisit;
                    return true;
                }
            }
        }
        return false;
    }

    private static bool IsReferenceSuffix(string value) => value.Length >= 3
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') && value.Any(char.IsAsciiDigit);

    /// <summary>Read only the action-specific fields and validate the exact BaytReel token. Providers can surface Meta's
    /// button.payload, interactive reply id, normalized interactiveId, or a postback/quick-reply payload.</summary>
    public static string? CallbackId(params JsonElement[] containers)
    {
        foreach (var container in containers)
        {
            if (FindCallbackId(container, 0) is { } id) return id;
        }
        return null;
    }

    private static string? FindCallbackId(JsonElement value, int depth)
    {
        if (value.ValueKind != JsonValueKind.Object || depth > 4) return null;
        foreach (var name in new[] { "interactiveId", "interactive_id", "buttonPayload", "button_payload", "buttonId", "quickReplyPayload", "quick_reply_payload", "postbackPayload", "postback_payload", "payload", "id" })
        {
            if (value.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String
                && TryParse(field.GetString(), out _, out _)) return field.GetString();
        }

        foreach (var name in new[] { "metadata", "interactive", "button", "button_reply", "quick_reply", "list_reply", "postback", "quickReply", "buttonReply", "listReply", "payload" })
        {
            if (value.TryGetProperty(name, out var inner) && FindCallbackId(inner, depth + 1) is { } id) return id;
        }
        return null;
    }

    public static string? CallbackTitle(JsonElement message)
    {
        if (message.ValueKind != JsonValueKind.Object) return null;
        if (message.TryGetProperty("button", out var button) && button.ValueKind == JsonValueKind.Object
            && button.TryGetProperty("text", out var buttonText) && buttonText.ValueKind == JsonValueKind.String)
            return buttonText.GetString();
        if (message.TryGetProperty("interactive", out var interactive) && interactive.ValueKind == JsonValueKind.Object)
        {
            foreach (var name in new[] { "button_reply", "quick_reply", "list_reply" })
                if (interactive.TryGetProperty(name, out var reply) && reply.ValueKind == JsonValueKind.Object
                    && reply.TryGetProperty("title", out var title) && title.ValueKind == JsonValueKind.String) return title.GetString();
        }
        return null;
    }

    public static string? Reference(string cardText)
    {
        var line = cardText.Split('\n').Select(l => l.Trim().Trim('\u2068', '\u2069'))
            .LastOrDefault(l => l.StartsWith("REF ", StringComparison.Ordinal));
        return line is null ? null : line[4..].Trim();
    }
}
