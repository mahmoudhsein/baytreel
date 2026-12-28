namespace BaytReel.Assistant.Leads;

/// <summary>
/// Places whose names look alike but are different, so the Assistant never takes one for the other. When the lead writes
/// the name in Arabic letters the spelling decides, whatever the model made of it. Pairs to watch (the first two are
/// handled here; the others are left to the model's <c>areaAlternative</c>, which makes the Assistant ask):
/// Dbayeh (ضبيه) and Dibbiyeh (دبيه); Jdeideh (Metn) and Jdeidet Marjayoun; Mansourieh (Metn) and Mansouriyeh (Chouf);
/// Hadath (Baabda) and Hadath el Jebbeh; Ain el Remmaneh and Ain el Mreisseh; Baabda and Baadaran; Dekwaneh and Dik el Mehdi.
/// </summary>
public static class AreaNames
{
    private static readonly (string[] Arabic, string English)[] Known =
    [
        (["ضبيه", "ضبية", "الضبيه", "الضبية"], "Dbayeh"),
        (["دبيه", "دبية", "الدبيه", "الدبية"], "Dibbiyeh"),
    ];

    // The source distinguishes Batroun Town from the wider Batroun district (including "Other in Batroun").
    // Keep the narrower component when the customer explicitly asks for the town itself, even if understanding
    // shortened it to Batroun. Do not narrow an unqualified district search or override a different chosen place.
    private static string? ResolveTownScope(string? fromModel, string message)
    {
        if (fromModel is null) return null;
        var area = fromModel.Trim();
        if (area.Equals("Batroun City", StringComparison.OrdinalIgnoreCase)
            || area.Equals("Batroun Town", StringComparison.OrdinalIgnoreCase))
            return "Batroun Town";

        if (!area.Equals("Batroun", StringComparison.OrdinalIgnoreCase)) return fromModel;
        var text = string.Join(" ", message.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        bool Has(string phrase) => text.Contains(phrase, StringComparison.OrdinalIgnoreCase);
        if (Has("not only") || Has("not just") || Has("مش بس") || Has("مش فقط") || Has("ليس فقط")
            || Has("mish bas") || Has("mesh bas") || Has("whole district") || Has("entire district")
            || Has("nearby villages are fine") || Has("كل القضاء") || Has("القرى كمان مقبولة"))
            return fromModel;

        if (Has("مدينة البترون نفسها فقط") || Has("بس بمدينة البترون نفسها")
            || Has("مدينة البترون فقط") || Has("Batroun town only") || Has("Batroun city only")
            || Has("only in Batroun town") || Has("only in Batroun city")
            || Has("Batroun town itself only") || Has("madinet l Batroun bas"))
            return "Batroun Town";

        return fromModel;
    }

    /// <summary>Preserve explicit town scope or the Arabic spelling of a known look-alike place; otherwise use what the model said.</summary>
    public static string? Resolve(string? fromModel, string message)
    {
        string? found = null;
        foreach (var (arabic, english) in Known)
        {
            if (arabic.Any(a => message.Contains(a, StringComparison.Ordinal)))
            {
                if (found is not null && found != english)
                {
                    return fromModel; // both named: leave it to the model
                }

                found = english;
            }
        }

        return found ?? ResolveTownScope(fromModel, message);
    }
}
