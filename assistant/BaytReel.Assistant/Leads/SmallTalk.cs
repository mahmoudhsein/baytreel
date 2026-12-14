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
        !arabic ? "Doing well, thank you! How are you?"
        : AutoReplies.IsArabic(text) ? "منيح الحمدلله، وإنت كيفك؟"
        : "Mneeh el hamdella, w inta/inti kifak?";

    public const string IdentityEn = "I'm BaytReel's virtual assistant. I can help you find a property, and a member of our team can take over whenever you like.";

    public const string IdentityAr = "أنا المساعد الافتراضي من BaytReel. بقدر ساعدك تلاقي عقار، وأي حدا من فريقنا بيقدر يتواصل معك بأي وقت بتحب.";
}
