using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using BaytReel.Core.Checks;
using BaytReel.Core.Listings;

namespace BaytReel.Core.Verticals.RealEstate.Rules;

// Rules that read a listing's own text the way a person would (architecture §4.8, "text rules"). Listing text is data:
// these only match fixed word lists against it. Findings about part of a text carry that part as the current value
// and the replacement as the suggestion ("200sqm" → "200 m²"), with params.part = "true", so the export says what to
// change inside the field rather than replacing the whole field.

/// <summary>Helpers for rules that point at a piece of a text field.</summary>
internal static partial class TextParts
{
    /// <summary>Title and description, the fields a person reads.</summary>
    public static IEnumerable<(string Field, string Text)> Texts(Listing l, bool title = true)
    {
        if (title && !string.IsNullOrWhiteSpace(l.Title))
        {
            yield return ("title", l.Title);
        }

        if (!string.IsNullOrWhiteSpace(l.Description))
        {
            yield return ("description", l.Description);
        }
    }

    /// <summary>A finding that replaces <paramref name="part"/> of <paramref name="field"/> with <paramref name="replacement"/>.</summary>
    public static FindingDraft Replace(FindingKind kind, string field, string part, string replacement, Dictionary<string, string>? extra = null)
    {
        var parameters = new Dictionary<string, string> { ["part"] = "true", ["quote"] = part };
        foreach (var (key, value) in extra ?? [])
        {
            parameters[key] = value;
        }

        return new FindingDraft(kind, FindingSeverity.Polish)
        {
            Field = field,
            CurrentValue = part,
            SuggestedValue = replacement,
            Params = parameters,
            Key = part.ToLowerInvariant(),
        };
    }

    /// <summary>Keeps the reader's capitals: "PAINT HOUSE" → "PENTHOUSE", "Paint house" → "Penthouse".</summary>
    public static string SameCase(string original, string replacement)
    {
        var letters = original.Where(char.IsLetter).ToList();
        if (letters.Count > 1 && letters.All(char.IsUpper))
        {
            return replacement.ToUpperInvariant();
        }

        return original.Length > 0 && char.IsUpper(original[0]) ? char.ToUpperInvariant(replacement[0]) + replacement[1..] : replacement;
    }

    /// <summary>
    /// Arabic-Indic digits to ASCII and thousands separators dropped (",", ".", "،" or "٬" before three digits):
    /// "١٧٥" → "175", "260,000" → "260000", "14،500" → "14500", "82.000" → "82000"; "2.5%" stays.
    /// </summary>
    public static string Digits(string value)
    {
        var text = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            text.Append(c switch
            {
                >= '\u0660' and <= '\u0669' => (char)('0' + (c - '\u0660')),
                >= '\u06F0' and <= '\u06F9' => (char)('0' + (c - '\u06F0')),
                _ => c,
            });
        }

        return Thousands().Replace(text.ToString(), "");
    }

    [GeneratedRegex(@"(?<=\d)[,.،٬](?=\d{3}(?!\d))")]
    private static partial Regex Thousands();

    [GeneratedRegex(@"\r?\n")]
    public static partial Regex Lines();

    [GeneratedRegex(@"[؀-ۿ]")]
    public static partial Regex Arabic();

    [GeneratedRegex(@"[A-Za-z]")]
    public static partial Regex Latin();
}

/// <summary>
/// The size written in ways that don't match ("200sqm", "200 SQM", "160 sq.m", "90m2"): each becomes "200 m²", the
/// vertical's unit. A title the title check already rewrites is left to it.
/// </summary>
public sealed partial class SizeFormatRule : IListingRule
{
    public string Code => "size_format";

    public int Version => 1;

    public string Vertical => Re.Vertical;

    public IEnumerable<FindingDraft> Check(Listing l, CheckContext context)
    {
        var rewritesTitle = l.Title is { } t && TitleFormatRule.Problems(t).Except(TitleFormatRule.HouseStyle(context)).Any()
            && TitleFormatRule.SuggestTitle(l) is not null;
        foreach (var (field, text) in TextParts.Texts(l, title: !rewritesTitle))
        {
            foreach (var match in Size().Matches(text).DistinctBy(m => m.Value.ToLowerInvariant()).Take(5))
            {
                yield return TextParts.Replace(FindingKind.Confirmed, field, match.Value, $"{match.Groups["n"].Value} m²");
            }
        }
    }

    // A number followed by a square-metre unit written another way. "m²" itself and square feet are left alone.
    [GeneratedRegex(@"(?<![\d.,])(?<n>\d{1,3}(?:,\d{3})+|\d+)\s*(?:sq\.?\s*m(?:eters?|etres?|trs?)?|sqms?|m2|m\^2|square\s+(?:meters?|metres?))(?![\p{L}\d])", RegexOptions.IgnoreCase)]
    private static partial Regex Size();
}

/// <summary>
/// Spelling mistakes agencies often make in listing words ("Paint houses" for penthouses, "appartment", "dinning
/// room"): a fixed list per vertical, so each one is certain. Words the AI review finds come as <c>ai_typo</c>.
/// </summary>
public sealed partial class KnownTypoRule : IListingRule
{
    public string Code => "known_typo";

    public int Version => 2;

    public string Vertical => Re.Vertical;

    /// <summary>Misspelling (a regex fragment) → the word. French spellings common in Lebanese listings are not mistakes.</summary>
    internal static readonly (string Wrong, string Right)[] Words =
    [
        (@"paint\s*houses", "penthouses"), (@"paint\s*house", "penthouse"), (@"pent\s+houses", "penthouses"), (@"pent\s+house", "penthouse"),
        ("appartments", "apartments"), ("appartment", "apartment"), ("apartmant", "apartment"), ("aparment", "apartment"), ("apartmnt", "apartment"),
        ("bedrom", "bedroom"), ("bedroms", "bedrooms"), ("bedrooom", "bedroom"),
        ("bathrom", "bathroom"), ("bathroms", "bathrooms"), ("bathrrom", "bathroom"),
        ("kitchin", "kitchen"), ("kitchn", "kitchen"), (@"dinning\s+rooms", "dining rooms"), (@"dinning\s+room", "dining room"),
        ("balconey", "balcony"), ("balcany", "balcony"), ("balconys", "balconies"), ("terase", "terrace"), ("terrase", "terrace"),
        ("elevater", "elevator"), ("elevetor", "elevator"), ("elavator", "elevator"), ("elavetor", "elevator"),
        ("generater", "generator"), ("recption", "reception"), ("receiption", "reception"), ("reciption", "reception"),
        ("luxurios", "luxurious"), ("luxary", "luxury"), ("luxery", "luxury"), ("spatious", "spacious"), ("spacios", "spacious"),
        ("furnitured", "furnished"), (@"sea\s+veiws?", "sea view"), ("veiw", "view"), ("veiws", "views"),
        ("mountian", "mountain"), ("montain", "mountain"), ("comission", "commission"), ("commision", "commission"),
        ("dublex", "duplex"), ("triblex", "triplex"), ("sqaure", "square"), ("metters", "meters"),
        ("jaccuzi", "jacuzzi"), ("jacuzy", "jacuzzi"), ("wardrob", "wardrobe"), (@"heigh\s+ceilings?", "high ceiling"),
        ("neighbourhod", "neighbourhood"), ("neighborhod", "neighborhood"), ("privte", "private"), ("parkng", "parking"),
        // Letter swaps and slips agencies repeat (found by reading real listings), and common Arabic title mistakes.
        ("apartmnet", "apartment"), ("apratment", "apartment"), ("aparttment", "apartment"), ("apartement", "apartment"),
        ("penthose", "penthouse"), ("pentouse", "penthouse"), ("bedrrom", "bedroom"), ("duplx", "duplex"),
        ("متب", "مكتب"), ("مكتبب", "مكتب"), ("للايحار", "للايجار"), ("للبيغ", "للبيع"),
    ];

    /// <summary>Words a listing uses; a Latin word that is one of these with two neighbouring letters swapped ("apartmnet") is a typo.</summary>
    private static readonly string[] Expected =
    [
        "apartment", "apartments", "bedroom", "bedrooms", "bathroom", "bathrooms", "kitchen", "balcony", "terrace", "elevator",
        "generator", "reception", "luxurious", "spacious", "furnished", "mountain", "commission", "duplex", "triplex", "penthouse",
        "penthouses", "parking", "building", "location", "residential", "apartments", "construction", "renovated", "available",
        "payment", "ceiling", "ceilings", "security", "storage", "garden", "fireplace", "bathtub", "entrance", "playground",
    ];

    [GeneratedRegex(@"\b[A-Za-z]{7,}\b")]
    private static partial Regex LatinWord();

    /// <summary>True when the two words differ only in two neighbouring letters.</summary>
    private static bool Swapped(string a, string b)
    {
        var i = 0;
        while (i < a.Length && a[i] == b[i])
        {
            i++;
        }

        return i < a.Length - 1 && a[i] == b[i + 1] && a[i + 1] == b[i] && string.CompareOrdinal(a, i + 2, b, i + 2, a.Length) == 0;
    }

    private static readonly Regex Pattern = new(
        @"\b(?:" + string.Join("|", Words.Select((w, i) => $"(?<w{i}>{w.Wrong})")) + @")\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    public IEnumerable<FindingDraft> Check(Listing l, CheckContext context)
    {
        foreach (var (field, text) in TextParts.Texts(l))
        {
            foreach (var match in Pattern.Matches(text).DistinctBy(m => m.Value.ToLowerInvariant()).Take(5))
            {
                var index = Enumerable.Range(0, Words.Length).First(i => match.Groups[$"w{i}"].Success);
                var right = Words[index].Right;
                // "high ceiling" keeps the plural it was written with.
                if (right == "high ceiling" && match.Value.EndsWith('s'))
                {
                    right += "s";
                }

                yield return TextParts.Replace(FindingKind.Confirmed, field, match.Value, TextParts.SameCase(match.Value, right));
            }

            // Not on the list: two neighbouring letters swapped in a word the listing is expected to use. Only swaps count:
            // a word one letter away may be another real word ("vocation").
            var listed = Pattern.Matches(text).Select(m => m.Value.ToLowerInvariant()).ToHashSet();
            foreach (var word in LatinWord().Matches(text).Select(m => m.Value).DistinctBy(w => w.ToLowerInvariant()).Take(20))
            {
                var lower = word.ToLowerInvariant();
                if (listed.Contains(lower) || Expected.Contains(lower))
                {
                    continue;
                }

                if (Expected.FirstOrDefault(d => d.Length == lower.Length && Swapped(d, lower)) is { } right)
                {
                    yield return TextParts.Replace(FindingKind.Confirmed, field, word, TextParts.SameCase(word, right));
                }
            }
        }
    }
}

/// <summary>
/// Phone numbers written into the description belong in the contact button. The suggestion removes only the
/// sentences or list items that hold them, never the whole text; the phone is shown masked, never stored whole.
/// Commission wording is fine and never flagged. The agency's own numbers (its profile's phones, or a number it prints in
/// several of its listings) are its contact line, not a problem. When removing would take a large part of the text
/// (a description that is one long block), a person checks instead and no value is suggested.
/// </summary>
public sealed partial class ContactInTextRule : IListingRule
{
    public string Code => "contact_in_text";

    public int Version => 2;

    public string Vertical => Re.Vertical;

    /// <summary>A number printed in at least this many active listings is the agency's own line.</summary>
    private const int OwnNumberListings = 3;

    private const int MaxFragment = 250;

    private const double MaxRemovedShare = 0.5;

    private const int MinKeptLetters = 40;

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CheckContext, HashSet<string>> Repeated = new();

    public IEnumerable<FindingDraft> Check(Listing l, CheckContext context)
    {
        if (string.IsNullOrWhiteSpace(l.Description))
        {
            yield break;
        }

        var own = OwnNumbers(context);
        var fragments = Fragments(l.Description)
            .Where(x => HasForeignPhone(x, own))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (fragments.Count == 0)
        {
            yield break;
        }

        var removed = fragments.Sum(x => x.Length);
        var kept = l.Description.Length - removed;
        var keptLetters = fragments.Aggregate(l.Description, (text, x) => text.Replace(x, "", StringComparison.Ordinal)).Count(char.IsLetter);
        // A fragment that is itself a big block, or most of the text, can't be cut out safely: a person looks.
        var safe = fragments.All(x => x.Length <= MaxFragment) && removed <= l.Description.Length * MaxRemovedShare && keptLetters >= MinKeptLetters && kept > 0;

        var shown = string.Join("\n", fragments.Select(Mask));
        yield return new FindingDraft(safe ? FindingKind.Confirmed : FindingKind.Verify, FindingSeverity.Polish)
        {
            Field = "description",
            CurrentValue = shown.Length <= 1000 ? shown : shown[..1000],
            SuggestedValue = safe ? "" : null,
            Params = new() { ["part"] = "true", ["what"] = "phone", ["lines"] = fragments.Count.ToString(CultureInfo.InvariantCulture) },
        };
    }

    /// <summary>
    /// The text in small pieces a person would cut out: lines, then sentences, then (for long runs) list items
    /// written with dashes or bullets. Each piece is an exact part of the text.
    /// </summary>
    internal static IEnumerable<string> Fragments(string text)
    {
        foreach (var line in TextParts.Lines().Split(text))
        {
            foreach (var sentence in Sentences().Split(line))
            {
                if (sentence.Trim() is not { Length: > 0 } trimmed)
                {
                    continue;
                }

                if (trimmed.Length <= 120)
                {
                    yield return trimmed;
                    continue;
                }

                foreach (var item in ListItems().Split(trimmed))
                {
                    if (item.Trim() is { Length: > 0 } piece)
                    {
                        yield return piece;
                    }
                }
            }
        }
    }

    private static bool HasForeignPhone(string fragment, HashSet<string> own) =>
        Phone().Matches(fragment).Any(m => CheckRunner.PhoneKey(m.Value) is not { } key || !own.Contains(key));

    private static HashSet<string> OwnNumbers(CheckContext context) => Repeated.GetValue(context, c =>
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var listing in c.Active)
        {
            foreach (var key in Phone().Matches(listing.Description ?? "").Select(m => CheckRunner.PhoneKey(m.Value)).OfType<string>().Distinct())
            {
                counts[key] = counts.GetValueOrDefault(key) + 1;
            }
        }

        var own = counts.Where(kv => kv.Value >= OwnNumberListings).Select(kv => kv.Key).ToHashSet(StringComparer.Ordinal);
        own.UnionWith(c.AgencyPhones);
        return own;
    });

    [GeneratedRegex(@"(?<=[.!?؟])\s+")]
    private static partial Regex Sentences();

    [GeneratedRegex(@"\s[-–•*]\s+|\s•\s*")]
    private static partial Regex ListItems();

    /// <summary>"call 81000760" → "call 81••••60": enough to find the line, not the number.</summary>
    internal static string Mask(string line) => Phone().Replace(line, m =>
    {
        var digits = m.Value.Where(char.IsAsciiDigit).ToArray();
        return digits.Length < 6 ? m.Value : $"{digits[0]}{digits[1]}{new string('•', digits.Length - 4)}{digits[^2]}{digits[^1]}";
    });

    // Lebanese numbers: mobiles (03, 70, 71, 76, 78, 79, 81) and any number written with +961/00961/0.
    [GeneratedRegex(@"(?<![\d$])(?:(?:\+|00)961[\s-]?|0)?(?:7[01689]|8[01])[\s-]?\d{3}[\s-]?\d{3}(?![\d%])|(?<![\d$])(?:(?:\+|00)961[\s-]?|0)3[\s-]?\d{3}[\s-]?\d{3}(?![\d%])|(?<![\d$])(?:\+|00)961[\s-]?\d[\s-]?\d{3}[\s-]?\d{3}(?!\d)")]
    private static partial Regex Phone();

}

/// <summary>
/// The text and the fields say different things: under construction vs ready, furnished vs unfurnished, or the
/// title's bedroom count vs the field. A rule sees that they disagree but not which is right, so a person checks.
/// </summary>
public sealed partial class DetailsContradictRule : IListingRule
{
    public string Code => "details_contradict";

    public int Version => 1;

    public string Vertical => Re.Vertical;

    public IEnumerable<FindingDraft> Check(Listing l, CheckContext context)
    {
        var text = $"{l.Title}\n{l.Description}";
        if (Re.Text(l, "condition") is { } condition)
        {
            var building = UnderConstruction().Match(text);
            var ready = Ready().Match(text);
            if (building.Success && condition is "new" or "excellent" or "good")
            {
                yield return Draft("attributes.condition", condition, building.Value, "condition");
            }
            else if (ready.Success && condition is "under_construction" or "shell_and_core")
            {
                yield return Draft("attributes.condition", condition, ready.Value, "condition");
            }
        }

        if (Re.Text(l, "furnished") is { } furnished)
        {
            var un = Unfurnished().Match(text);
            var yes = Furnished().Match(text);
            if (furnished == "unfurnished" && yes.Success)
            {
                yield return Draft("attributes.furnished", furnished, yes.Value, "furnished");
            }
            else if (furnished == "furnished" && un.Success)
            {
                yield return Draft("attributes.furnished", furnished, un.Value, "furnished");
            }
        }

        if (Re.Int(l, "bedrooms") is { } bedrooms && l.Title is { } title)
        {
            var stated = Bedrooms().Matches(TextParts.Digits(title))
                .Select(m => int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture)).Distinct().ToList();
            if (stated.Count == 1 && stated[0] != bedrooms)
            {
                yield return Draft("attributes.bedrooms", bedrooms.ToString(CultureInfo.InvariantCulture),
                    Bedrooms().Match(TextParts.Digits(title)).Value, "bedrooms");
            }
        }

        static FindingDraft Draft(string field, string current, string quote, string aspect) =>
            new(FindingKind.Verify, FindingSeverity.Serious)
            {
                Field = field,
                CurrentValue = current,
                Params = new() { ["quote"] = quote.Trim(), ["aspect"] = aspect },
                Key = aspect,
            };
    }

    [GeneratedRegex(@"\bunder[\s-]+construction\b|\boff[\s-]+plan\b|قيد\s+الإنشاء|قيد\s+الانشاء|قيد\s+البناء|على\s+الخريطة", RegexOptions.IgnoreCase)]
    private static partial Regex UnderConstruction();

    [GeneratedRegex(@"\bready\s+to\s+move(?:\s+in)?\b|\bmove[\s-]+in\s+ready\b|\bready\s+for\s+(?:occupancy|living)\b|جاهزة?\s+للسكن|جاهزة?\s+للتسليم", RegexOptions.IgnoreCase)]
    private static partial Regex Ready();

    // "furnished" alone, not "unfurnished", "semi furnished" or "non-furnished".
    [GeneratedRegex(@"(?<!\b(?:un|non|semi|semi-|partially|partly)\s?-?)\b(?:fully\s+)?furnished\b|(?<!غير\s|نصف\s)مفروشة?(?!\s+جزئي)", RegexOptions.IgnoreCase)]
    private static partial Regex Furnished();

    [GeneratedRegex(@"\bun-?furnished\b|\bnon-?furnished\b|غير\s+مفروشة?", RegexOptions.IgnoreCase)]
    private static partial Regex Unfurnished();

    [GeneratedRegex(@"\b(?<n>\d{1,2})\s*-?\s*(?:bed(?:room)?s?|brs?|bdrs?)\b|(?<n>\d{1,2})\s*غرف(?:ة)?\s+نوم", RegexOptions.IgnoreCase)]
    private static partial Regex Bedrooms();
}

/// <summary>
/// The site's catch-all area ("Other in Batroun") instead of the real one. When the text names exactly one of the
/// agency's own areas in that region, it is the suggestion (likely); otherwise a person names it (verify).
/// </summary>
public sealed partial class VagueLocationRule : IListingRule
{
    public string Code => "vague_location";

    public int Version => 1;

    public string Vertical => Re.Vertical;

    public IEnumerable<FindingDraft> Check(Listing l, CheckContext context)
    {
        if (l.Location is not { } location || Other().Match(location) is not { Success: true } other)
        {
            yield break;
        }

        var region = other.Groups["region"].Value.Trim();
        var text = $"{l.Title}\n{l.Description}";
        // The agency's own areas in that region ("Kfaraabida, Batroun"), named in the text as a whole word.
        var named = context.Active
            .Select(x => x.Location).OfType<string>()
            .Where(x => !Other().IsMatch(x) && x.Contains(',') && x[(x.LastIndexOf(',') + 1)..].Trim().Equals(region, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(x => x.Split(',')[0].Trim() is { Length: >= 4 } area
                && !area.Equals(region, StringComparison.OrdinalIgnoreCase)
                && Regex.IsMatch(text, $@"(?<!\p{{L}}){Regex.Escape(area)}(?!\p{{L}})", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1)))
            .ToList();

        yield return named.Count == 1
            ? new FindingDraft(FindingKind.Likely, FindingSeverity.Missing)
            {
                Field = "location",
                CurrentValue = location,
                SuggestedValue = named[0],
                Params = new() { ["region"] = region, ["source"] = "text" },
            }
            : new FindingDraft(FindingKind.Verify, FindingSeverity.Missing)
            {
                Field = "location",
                CurrentValue = location,
                Params = new() { ["region"] = region },
            };
    }

    [GeneratedRegex(@"^\s*other\s+in\s+(?<region>.+?)(?:,.*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex Other();
}

/// <summary>
/// The text gives the price as a starting price ("starting from $350,000", "ابتداءً من") while the price field
/// reads as the price of this unit. A person decides whether the field should say "from".
/// </summary>
public sealed partial class StartingPriceRule : IListingRule
{
    public string Code => "starting_price";

    public int Version => 1;

    public string Vertical => Re.Vertical;

    public IEnumerable<FindingDraft> Check(Listing l, CheckContext context)
    {
        if (l.PriceAmount is null || StartingFrom().Match($"{l.Title}\n{l.Description}") is not { Success: true } match)
        {
            yield break;
        }

        yield return new FindingDraft(FindingKind.Verify, FindingSeverity.Serious)
        {
            Field = "price_amount",
            CurrentValue = l.PriceAmount.Value.ToString(CultureInfo.InvariantCulture),
            Params = new() { ["quote"] = match.Value.Trim(), ["price"] = Re.Money(l.PriceAmount.Value) },
        };
    }

    [GeneratedRegex(@"\bstarting\s+(?:from|at)\b|\bstarting\s+price\b|\bprices?\s+start(?:s|ing)?\b|\bfrom\s*(?:usd|\$)\s*\d|\bà\s+partir\s+de\b|ابتداءً?\s+من|ابتداء\s+من|اعتباراً?\s+من\s+\d|(?:تبدأ|يبدأ)\s+(?:الأسعار\s+)?من", RegexOptions.IgnoreCase)]
    private static partial Regex StartingFrom();
}

/// <summary>
/// The English and Arabic parts of a description give different numbers for the same fact (bedrooms, size,
/// price). Which one is right needs a person.
/// </summary>
public sealed partial class LanguageMismatchRule : IListingRule
{
    public string Code => "language_mismatch";

    public int Version => 1;

    public string Vertical => Re.Vertical;

    public IEnumerable<FindingDraft> Check(Listing l, CheckContext context)
    {
        if (string.IsNullOrWhiteSpace(l.Description))
        {
            yield break;
        }

        var lines = TextParts.Lines().Split(l.Description);
        var arabic = string.Join("\n", lines.Where(x => TextParts.Arabic().Matches(x).Count > TextParts.Latin().Matches(x).Count));
        var english = string.Join("\n", lines.Where(x => TextParts.Latin().Matches(x).Count >= TextParts.Arabic().Matches(x).Count && TextParts.Latin().IsMatch(x)));
        if (arabic.Length == 0 || english.Length == 0)
        {
            yield break;
        }

        foreach (var (aspect, en, ar) in new[] { ("bedrooms", EnBedrooms(), ArBedrooms()), ("size", EnSize(), ArSize()), ("price", EnPrice(), ArPrice()) })
        {
            var inEnglish = Values(en, english);
            var inArabic = Values(ar, arabic);
            if (inEnglish.Count == 1 && inArabic.Count == 1 && inEnglish[0] != inArabic[0])
            {
                yield return new FindingDraft(FindingKind.Verify, FindingSeverity.Serious)
                {
                    Field = "description",
                    Params = new() { ["aspect"] = aspect, ["en"] = inEnglish[0], ["ar"] = inArabic[0] },
                    Key = aspect,
                };
            }
        }
    }

    private static List<string> Values(Regex pattern, string text) =>
        pattern.Matches(TextParts.Digits(text)).Select(m => m.Groups["n"].Value.TrimStart('0')).Where(v => v.Length > 0).Distinct().ToList();

    // "3 bedrooms", and "1 master bedroom", "2 regular bedrooms": a text that counts its bedrooms in parts gives
    // several numbers and is left alone.
    [GeneratedRegex(@"\b(?<n>\d{1,2})\s*(?:[a-z]+\s+){0,2}bed(?:room)?s?\b", RegexOptions.IgnoreCase)]
    private static partial Regex EnBedrooms();

    [GeneratedRegex(@"(?<n>\d{1,2})\s*غرف(?:ة)?\s+نوم")]
    private static partial Regex ArBedrooms();

    [GeneratedRegex(@"(?<n>\d{2,7})\s*(?:sq\.?\s*m\w*|sqm|m²|m2|square\s+met)", RegexOptions.IgnoreCase)]
    private static partial Regex EnSize();

    [GeneratedRegex(@"(?<n>\d{2,7})\s*(?:متر|م²|م2)")]
    private static partial Regex ArSize();

    [GeneratedRegex(@"(?:\$|usd)\s*(?<n>\d{4,10})|(?<n>\d{4,10})\s*(?:\$|usd)", RegexOptions.IgnoreCase)]
    private static partial Regex EnPrice();

    [GeneratedRegex(@"(?<n>\d{4,10})\s*(?:دولار|\$)|\$\s*(?<n>\d{4,10})")]
    private static partial Regex ArPrice();
}
