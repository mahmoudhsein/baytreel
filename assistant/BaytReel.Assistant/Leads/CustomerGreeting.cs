using System.Globalization;

namespace BaytReel.Assistant.Leads;

/// <summary>Names from WhatsApp are display data, not model instructions. Use only a plausible first name in chat.</summary>
public static class CustomerGreeting
{
    private static readonly HashSet<string> Placeholders = new(StringComparer.OrdinalIgnoreCase)
    {
        "unknown", "null", "none", "anonymous", "customer", "user", "guest", "contact", "whatsapp", "test", "مجهول", "عميل",
    };

    public static string? ProfileName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl)) return null;
        var cleaned = string.Join(" ", value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return cleaned.Length <= LeadConfiguration.NameMaxLength && FirstName(cleaned) is not null ? cleaned : null;
    }

    public static string? FirstName(string? value)
    {
        var first = value?.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (string.IsNullOrEmpty(first) || first.Length > 35 || Placeholders.Contains(first) || !char.IsLetter(first[0])
            || first.Any(c => !char.IsLetter(c) && char.GetUnicodeCategory(c) is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark)
                && c is not ('-' or '\'' or '’'))) return null;
        return first;
    }

    public static string Personalize(string text, string? name, ReplyLocale locale)
    {
        var first = FirstName(name);
        if (first is null) return text;
        var fresh = locale.Pick(AutoReplies.FreshStartEn, AutoReplies.FreshStartAr, AutoReplies.FreshStartArabizi);
        var freshNamed = locale.Pick($"Welcome back, {first}! Let's start a new search.",
            $"أهلًا {first} من جديد! خلينا نبلش بحث جديد.", $"Ahla {first} min jdid! Khallina nballesh ba7es jdid.");
        var index = text.IndexOf(fresh, StringComparison.Ordinal);
        if (index >= 0) return text[..index] + freshNamed + text[(index + fresh.Length)..];

        var opening = locale.Pick("Welcome!", "أهلًا وسهلًا!", "Ahla w sahla!");
        var named = locale.Pick($"Hi {first}!", $"أهلًا {first}!", $"Ahla {first}!");
        // The built-in greeting may follow the answer to "how are you?". Replace it instead of greeting twice.
        index = text.IndexOf(opening, StringComparison.Ordinal);
        if (index >= 0) return text[..index] + named + text[(index + opening.Length)..];

        return named + " " + text;
    }
}
