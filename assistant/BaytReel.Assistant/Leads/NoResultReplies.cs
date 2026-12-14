namespace BaytReel.Assistant.Leads;

/// <summary>
/// The fixed replies for a search that found nothing: either ask for what the lead still hasn't said, or say the team will
/// check. Written in code, not by the model, so they never repeat the lead's details back and "the team will check" is only
/// ever said after a search came back empty with nothing left to ask.
/// </summary>
public static class NoResultReplies
{
    public const string TeamWillCheckEn = "Nothing in our current listings fits that yet, but the team will check what's available and get back to you soon.";

    public const string TeamWillCheckAr = "ما في شي بالقوائم الحالية بيناسب طلبك حاليًا، بس فريقنا رح يتأكد شو متوفر ويرجع لعندك قريبًا.";

    private static readonly string[] NoBedrooms = ["land", "office", "shop", "warehouse", "store"];

    /// <summary>What the lead still hasn't said, in the order the Assistant asks: deal, kind, area, bedrooms, budget.</summary>
    public static IReadOnlyList<string> Missing(LeadWants wants)
    {
        var missing = new List<string>();
        if (wants.DealType is null)
        {
            missing.Add("deal");
        }

        // A number of bedrooms already says the lead wants a home (apartment, house...), so the kind is not asked.
        if (string.IsNullOrWhiteSpace(wants.Category) && wants.Bedrooms is null)
        {
            missing.Add("category");
        }

        if (string.IsNullOrWhiteSpace(wants.Area))
        {
            missing.Add("area");
        }

        if (wants.Bedrooms is null && !NoBedrooms.Contains(wants.Category?.Trim().ToLowerInvariant() ?? string.Empty))
        {
            missing.Add("bedrooms");
        }

        if (wants.MaxPrice is null)
        {
            missing.Add("budget");
        }

        return missing;
    }

    /// <summary>One short question for what is missing; the lead's own words are never echoed.</summary>
    public static string Ask(IReadOnlyList<string> missing, bool arabic)
    {
        if (missing.Count == 1)
        {
            return (missing[0], arabic) switch
            {
                ("deal", true) => "بدك تشتري أو تستأجر؟",
                ("deal", false) => "Are you looking to buy or to rent?",
                ("category", true) => "شو نوع العقار يلي بتدور عليه؟",
                ("category", false) => "What kind of property are you looking for?",
                ("area", true) => "بأي منطقة؟",
                ("area", false) => "Which area?",
                ("bedrooms", true) => "كم غرفة نوم بدك؟",
                ("bedrooms", false) => "How many bedrooms would you like?",
                (_, true) => "شو ميزانيتك تقريبًا؟",
                _ => "What budget do you have in mind?",
            };
        }

        var parts = missing.Select(m => (m, arabic) switch
        {
            ("deal", true) => "شراء أو إيجار",
            ("deal", false) => "whether you want to buy or rent",
            ("category", true) => "نوع العقار",
            ("category", false) => "the kind of property",
            ("area", true) => "المنطقة",
            ("area", false) => "the area",
            ("bedrooms", true) => "عدد غرف النوم",
            ("bedrooms", false) => "the number of bedrooms",
            (_, true) => "الميزانية",
            _ => "your budget",
        }).ToList();
        var last = parts[^1];
        var head = string.Join(arabic ? "، " : ", ", parts.Take(parts.Count - 1));
        return arabic ? $"ممكن تخبرني عن {head} و{last}؟" : $"Could you tell me {head} and {last}?";
    }
}
