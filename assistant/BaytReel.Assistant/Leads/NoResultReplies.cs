namespace BaytReel.Assistant.Leads;

/// <summary>
/// The fixed replies for a search that found nothing: either ask for what the lead still hasn't said, or say the team will
/// check. Written in code, not by the model, so they never repeat the lead's details back and "the team will check" is only
/// ever said after a search came back empty with nothing left to ask.
/// </summary>
public static class NoResultReplies
{
    public const string TeamWillCheckEn = "Nothing in our current listings fits that yet, but the team will check what's available and get back to you soon.";

    public const string TeamWillCheckAr = "حاليًا ما في شي بالقوائم بيناسب طلبك، بس رح يتأكد الفريق ويرجع لعندك بأقرب وقت.";

    public const string TeamWillCheckArabizi = "Halla2 ma fi shi byeneseb talabik, bas el fari2 rah yet2akkad w yerja3 y7kik ba2rab wa2et.";

    private static readonly string[] NoBedrooms = ["land", "office", "shop", "warehouse", "store"];

    /// <summary>What the lead still hasn't said, in the order the Assistant asks: deal, kind, area, bedrooms, budget.</summary>
    public static IReadOnlyList<string> Missing(LeadWants wants)
    {
        var missing = new List<string>();
        if (wants.DealType is null && !wants.IsUnrestricted("deal"))
        {
            missing.Add("deal");
        }

        // A number of bedrooms already says the lead wants a home (apartment, house...), so the kind is not asked.
        if (string.IsNullOrWhiteSpace(wants.Category) && wants.Bedrooms is null && !wants.IsUnrestricted("category"))
        {
            missing.Add("category");
        }

        if (string.IsNullOrWhiteSpace(wants.Area) && !wants.IsUnrestricted("area"))
        {
            missing.Add("area");
        }

        if (wants.Bedrooms is null && !wants.IsUnrestricted("bedrooms") && !NoBedrooms.Contains(wants.Category?.Trim().ToLowerInvariant() ?? string.Empty))
        {
            missing.Add("bedrooms");
        }

        if (wants.MaxPrice is null && !wants.IsUnrestricted("budget"))
        {
            missing.Add("budget");
        }

        return missing;
    }

    /// <summary>
    /// One short question for what is missing; the lead's own words are never echoed. Each single question has two wordings,
    /// picked by <paramref name="seed"/> (the lead's number), so the same chat doesn't sound like a form.
    /// </summary>
    public static string Ask(IReadOnlyList<string> missing, ReplyLocale locale, int seed = 0)
    {
        if (locale != ReplyLocale.Arabizi) return Ask(missing, locale == ReplyLocale.Arabic, seed);
        if (missing.Count == 1) return missing[0] switch
        {
            "deal" => "Badak teshtere aw testa2jer?",
            "category" => "Sho no3 el 3a2ar li badak yeh?",
            "area" => "Bi ayya manta2a?",
            "bedrooms" => "Kam ghorfet nom badak?",
            _ => "Adde el budget taba3ak ta2riban?",
        };
        var parts = missing.Select(m => m switch
        {
            "deal" => "teshtere aw testa2jer",
            "category" => "no3 el 3a2ar",
            "area" => "ayya manta2a",
            "bedrooms" => "kam ghorfet nom",
            _ => "el budget",
        }).ToList();
        return "Khabberne shway: " + string.Join(", ", parts.Take(parts.Count - 1)) + " w " + parts[^1] + "?";
    }

    public static string Ask(IReadOnlyList<string> missing, bool arabic, int seed = 0)
    {
        if (missing.Count == 1)
        {
            var second = seed % 2 == 1;
            return (missing[0], arabic) switch
            {
                ("deal", true) => second ? "شراء أو إيجار؟" : "بدك تشتري أو تستأجر؟",
                ("deal", false) => second ? "Buying or renting?" : "Are you looking to buy or to rent?",
                ("category", true) => second ? "شو نوع العقار يلي بدك ياه؟" : "أي نوع عقار بتدور عليه؟",
                ("category", false) => second ? "What type of place are you after?" : "What kind of property do you have in mind?",
                ("area", true) => second ? "بأي منطقة حابب؟" : "بأي منطقة؟",
                ("area", false) => second ? "Which area are you thinking of?" : "Which area?",
                ("bedrooms", true) => second ? "قديش غرف نوم بدك؟" : "كم غرفة نوم بدك؟",
                ("bedrooms", false) => second ? "How many bedrooms do you need?" : "How many bedrooms?",
                (_, true) => second ? "وقديش ميزانيتك تقريبًا؟" : "شو ميزانيتك تقريبًا؟",
                _ => second ? "And roughly what budget?" : "What's your budget, roughly?",
            };
        }

        var parts = missing.Select(m => (m, arabic) switch
        {
            ("deal", true) => "تشتري أو تستأجر",
            ("deal", false) => "buy or rent",
            ("category", true) => "أي نوع عقار",
            ("category", false) => "what kind of property",
            ("area", true) => "بأي منطقة",
            ("area", false) => "which area",
            ("bedrooms", true) => "كم غرفة نوم",
            ("bedrooms", false) => "how many bedrooms",
            (_, true) => "الميزانية",
            _ => "your budget",
        }).ToList();
        var last = parts[^1];
        var head = string.Join(arabic ? "، " : ", ", parts.Take(parts.Count - 1));
        return arabic ? $"عيوني، خبرني: {head} و{last}؟" : $"A few quick things so I can help: {head} and {last}?";
    }
}
