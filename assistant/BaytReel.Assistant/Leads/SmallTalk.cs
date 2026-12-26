namespace BaytReel.Assistant.Leads;

/// <summary>
/// The friendly first line when a lead opens with "how are you" ("hi kifak", "kifik", "كيفك"): answered once, briefly, in the
/// lead's own script, before the usual questions. Gender-neutral, and never a claim to be a person; <see cref="Identity"/>
/// answers honestly when the lead asks whether they are talking to a bot.
/// </summary>
public static class SmallTalk
{
    private static readonly string[] Phrases =
    [
        "kifak", "kifik", "kifkon", "kifak", "keefak", "keefik", "kefak", "kefik", "kifek", "kif halak", "kif halik", "kif el hal", "kif el 7al",
        "kif 7alak", "kif 7alik", "how are you", "how r u", "how are u", "كيفك", "كيفكن", "كيف حالك", "كيف حالكم", "كيف الحال", "شلونك", "شو اخبارك", "شو أخبارك",
    ];

    public static bool HowAreYou(string? text)
    {
        var lowered = (text ?? string.Empty).ToLowerInvariant();
        return Phrases.Any(lowered.Contains);
    }

    /// <summary>The reply to "how are you": Arabic letters get Arabic, Arabizi gets Arabizi, English gets English.</summary>
    public static string Reply(string? text, bool arabic) =>
        !arabic ? "Doing great, thanks! And you?"
        : AutoReplies.IsArabic(text) ? "منيح الحمدلله، وإنت كيفك؟"
        : "Mneeh el hamdella, w inta/inti kifak?";

    private static readonly string[] NamePhrases =
    [
        "shu esmak", "shu ismak", "shou esmak", "shou ismak", "chou esmak", "chou ismak", "shu esmik", "shu ismik", "esmak eh", "ismak eh",
        "what's your name", "what is your name", "whats your name", "your name", "اسمك", "إسمك", "شو اسمك", "ما اسمك",
    ];

    /// <summary>The lead asks what the Assistant is called.</summary>
    public static bool AsksName(string? text)
    {
        var lowered = (text ?? string.Empty).ToLowerInvariant();
        return NamePhrases.Any(lowered.Contains);
    }

    public static string Reply(ReplyLocale locale) => locale.Pick("Doing great, thanks! And you?", "منيح الحمدلله، وإنت كيفك؟", "Mneeh el hamdella, w inta/inti kifak?");

    public static string Questions(ReplyLocale locale) => locale.Pick(Questions(false), Questions(true),
        "Khabberne sho 3am tdawwer 3leh: teshtere aw testa2jer, el manta2a, kam ghorfet nom w el budget.");

    public static string Introduction(string name, string agency, ReplyLocale locale) =>
        locale == ReplyLocale.Arabizi ? Introduction(name, agency, "", true) : Introduction(name, agency, locale == ReplyLocale.Arabic ? "عربي" : "", locale == ReplyLocale.Arabic);

    public static string Identity(string name, string agency, ReplyLocale locale) =>
        locale == ReplyLocale.Arabizi ? Identity(name, agency, "", true) : Identity(name, agency, locale == ReplyLocale.Arabic ? "عربي" : "", locale == ReplyLocale.Arabic);

    /// <summary>The usual opening questions, in the lead's language (also the tail of the welcome).</summary>
    public static string Questions(bool arabic) => arabic
        ? "خبرني شو بتدور عليه: شراء أو إيجار، المنطقة، كم غرفة نوم والميزانية تقريبًا."
        : "Tell me what you're looking for: buy or rent, the area, how many bedrooms and roughly your budget.";

    /// <summary>"I'm Nour, the agency's virtual assistant": the name, and the truth about what it is. Never a claim to be a person.</summary>
    public static string Introduction(string name, string agency, string? text, bool arabic) =>
        !arabic ? $"I'm {name}, {agency}'s virtual assistant."
        : AutoReplies.IsArabic(text) ? $"أنا {name}، المساعد الافتراضي لـ{agency}."
        : $"Ana {name}, el mosa3ed el iftiradi la {agency}.";

    /// <summary>The honest answer to "are you a person or a bot?".</summary>
    public static string Identity(string name, string agency, string? text, bool arabic) =>
        !arabic ? $"I'm {name}, {agency}'s virtual assistant, not a person. I can help you find a property, and someone from the team can step in whenever you like."
        : AutoReplies.IsArabic(text) ? $"أنا {name}، المساعد الافتراضي لـ{agency}، مش شخص حقيقي. بقدر ساعدك تلاقي عقار، وأي حدا من الفريق بيقدر يتدخّل بأي وقت بتحب."
        : $"Ana {name}, el mosa3ed el iftiradi la {agency}, mesh shakhs 7a2i2i. Fini sa3dak tla2e 3a2ar, w ayya wa2et bte7ba wa7ad men el fari2 byetwasal ma3ak.";
}
