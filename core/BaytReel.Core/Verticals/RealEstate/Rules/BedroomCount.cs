using System.Globalization;
using System.Text.RegularExpressions;

namespace BaytReel.Core.Verticals.RealEstate.Rules;

/// <summary>
/// A bedroom total is evidence only when the text states it unambiguously. A master bedroom is a bedroom,
/// but a separately listed master may be an additional room or a subset of the ordinary count.
/// </summary>
public static partial class BedroomCount
{
    public sealed record Reading(int Total, string Quote);

    public static bool MentionsMaster(string? text) => MasterMention().IsMatch(TextParts.Digits(text ?? ""));

    public static Reading? Read(string? text)
    {
        var normalized = TextParts.Digits(text ?? "");
        if (Range().IsMatch(normalized))
        {
            return null;
        }

        var masters = Masters().Matches(normalized).Cast<Match>().ToList();
        var plain = Bedrooms().Matches(normalized).Cast<Match>()
            .Where(m => masters.All(master => m.Index >= master.Index + master.Length || master.Index >= m.Index + m.Length))
            .ToList();

        var counts = plain.Select(Number).Distinct().ToList();
        if (counts.Count != 1 || counts[0] is <= 0 or >= 50)
        {
            return null;
        }

        var ordinary = counts[0];
        if (!MentionsMaster(normalized))
        {
            return new Reading(ordinary, plain[0].Value.Trim());
        }

        // Multiple breakdowns (e.g. bilingual repetition) or an uncounted master are not a clear total.
        if (masters.Count != 1 || plain.Count != 1)
        {
            return null;
        }

        var master = masters[0];
        var first = plain[0];
        var masterCount = Number(master);
        if (masterCount is <= 0 or >= 50)
        {
            return null;
        }

        // "3 bedrooms including 1 master bedroom" (or a parenthetical breakdown).
        // A comma or a new line alone does not prove whether the master is included.
        var before = first.Index < master.Index ? first : master;
        var after = first.Index < master.Index ? master : first;
        var separator = normalized[(before.Index + before.Length)..after.Index];
        var quote = normalized[before.Index..(after.Index + after.Length)].Trim();
        if (before == first && Included().IsMatch(separator))
        {
            return masterCount <= ordinary ? new Reading(ordinary, quote) : null;
        }

        if (Additional().IsMatch(separator) && ordinary + masterCount < 50)
        {
            return new Reading(ordinary + masterCount, quote);
        }

        return null;
    }

    private static int Number(Match match)
    {
        var value = match.Groups["n"].Value;
        return value.Equals("one", StringComparison.OrdinalIgnoreCase) || value.Equals("a", StringComparison.OrdinalIgnoreCase)
            ? 1 : int.Parse(value, CultureInfo.InvariantCulture);
    }

    [GeneratedRegex(@"(?<![\d.])(?<n>[0-9]{1,2})\s*-?\s*(?:(?:regular|standard|additional|spacious|large|small)\s+)?(?:bed(?:room)?s?|brs?|bdrs?)\b|(?<![\d.])(?<n>[0-9]{1,2})\s*غرف(?:ة)?\s+نوم", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Bedrooms();

    [GeneratedRegex(@"(?<![\d.])(?<n>[0-9]{1,2}|\b(?:one|a))\s*(?:master(?:[\s-]*(?:bed(?:room)?s?|suites?))?\b|غرف(?:ة)?\s+(?:نوم\s+)?(?:ماستر|رئيسي(?:ة)?)|ماستر)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Masters();

    [GeneratedRegex(@"\bmaster[\s-]*(?:bed(?:room)?s?|suites?)\b|\b(?:\d{1,2}|one|a)\s+master\b|ماستر|غرف(?:ة)?\s+(?:نوم\s+)?رئيسي(?:ة)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MasterMention();

    [GeneratedRegex(@"^\s*[,;،]?\s*(?:including|of\s+which|of\s+them|منها|بما\s+فيها|\()\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Included();

    [GeneratedRegex(@"^\s*[,;،]?\s*(?:\+|plus|and|in\s+addition\s+to|as\s+well\s+as|و|بالإضافة\s+إلى)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Additional();

    [GeneratedRegex(@"(?<![\d.])\d{1,2}\s*(?:-|–|to|or|إلى|او|أو)\s*\d{1,2}\s*-?\s*(?:bed(?:room)?s?|brs?|bdrs?|غرف(?:ة)?\s+نوم)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Range();
}
