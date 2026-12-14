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

    /// <summary>The area the lead wrote in Arabic letters when it is one of the look-alike places; otherwise what the model said.</summary>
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

        return found ?? fromModel;
    }
}
