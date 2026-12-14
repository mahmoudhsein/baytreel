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

    public int Version => 2;

    public string Vertical => Re.Vertical;

    public IEnumerable<FindingDraft> Check(Listing l, CheckContext context)
    {
        var rewritesTitle = l.Title is { } t && TitleFormatRule.Problems(t).Except(TitleFormatRule.HouseStyle(context)).Any()
            && TitleFormatRule.SuggestTitle(l) is not null;
        foreach (var (field, text) in TextParts.Texts(l, title: !rewritesTitle))
        {
            foreach (var match in Size().Matches(text).DistinctBy(m => m.Value.ToLowerInvariant()).Take(5))
            {
                // Only the notation changes, the number stays as written. When the structured size says another number, that
                // conflict is for a person (area_vs_text): this one is then no sure fix and never part of an "approve all".
                var number = decimal.TryParse(match.Groups["n"].Value.Replace(",", "", StringComparison.Ordinal), NumberStyles.Number, CultureInfo.InvariantCulture, out var n) ? n : (decimal?)null;
                var conflict = Re.Int(l, "size_sqm") is { } size && Re.PropertyType(l) != "land" && number is { } value && !Cross.Close(value, size);
                yield return TextParts.Replace(conflict ? FindingKind.Likely : FindingKind.Confirmed, field, match.Value, $"{match.Groups["n"].Value} m²",
                    conflict ? new() { ["conflict"] = "size" } : null);
            }
        }
    }

    // A number followed by a square-metre unit written another way. "m²" itself and square feet are left alone.
    [GeneratedRegex(@"(?<![\p{L}\d.,])(?<n>\d{1,3}(?:,\d{3})+(?:\.\d+)?|\d+(?:\.\d+)?)\s*(?:sq\.?\s*m(?:eters?|etres?|trs?)?|sqms?|m2|m\^2|square\s+(?:meters?|metres?))(?![\p{L}\d])", RegexOptions.IgnoreCase)]
    private static partial Regex Size();
}

/// <summary>
/// Spelling mistakes agencies often make in listing words ("Paint houses" for penthouses, "appartment", "dinning
/// room"): a fixed list per vertical, so each one is certain. Words the AI review finds come as <c>ai_typo</c>.
/// </summary>
public sealed partial class KnownTypoRule : IListingRule
{
    public string Code => "known_typo";

    public int Version => 3;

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
                // "Paint houses" next to townhouses in the other language is not safely "penthouses": text_wording asks.
                if (right.StartsWith("penthouse", StringComparison.Ordinal) && TextAmbiguity.PaintHouse(l))
                {
                    continue;
                }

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
                && Regex.Matches(text, $@"(?<!\p{{L}}){Regex.Escape(area)}(?!\p{{L}})", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1))
                    .Any(m => !Proximity().IsMatch(text[Math.Max(0, m.Index - 40)..m.Index])))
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

    // "near X", "5 minutes from X", "بالقرب من X": where something is close to, not where the property is.
    [GeneratedRegex(@"(?:\bnear|\bclose\s+to|\bnext\s+to|\bnearby|\bminutes?\s+(?:from|to|away\s+from)|\bwalking\s+distance\s+(?:from|to)|\baround|بالقرب\s+من|قرب|بجوار|على\s+مقربة\s+من)\s+(?:the\s+)?(?:[\p{L}'’-]+\s+){0,2}$", RegexOptions.IgnoreCase)]
    private static partial Regex Proximity();

    [GeneratedRegex(@"^\s*other\s+in\s+(?<region>.+?)(?:,.*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex Other();
}

/// <summary>
/// The text gives the same amount as the price field as a starting price ("starting from $350,000", "ابتداءً من") while
/// the field reads as the price of this unit. A person decides whether the field should say "from". An amount that is
/// another figure (a deposit, an instalment, a price per m², another unit) is another offer and raises nothing; so does
/// a "from" with no amount. The amount is never changed.
/// </summary>
public sealed partial class StartingPriceRule : IListingRule
{
    public string Code => "starting_price";

    public int Version => 2;

    public string Vertical => Re.Vertical;

    public IEnumerable<FindingDraft> Check(Listing l, CheckContext context)
    {
        if (l.PriceAmount is not > 0)
        {
            yield break;
        }

        var text = TextParts.Digits($"{l.Title}\n{l.Description}");
        foreach (Match match in StartingFrom().Matches(text))
        {
            var amount = long.Parse(match.Groups["n"].Value, CultureInfo.InvariantCulture);
            var before = text[Math.Max(0, match.Index - 40)..match.Index];
            var after = text[(match.Index + match.Length)..Math.Min(text.Length, match.Index + match.Length + 20)];
            if (!Cross.Close(amount, l.PriceAmount.Value, 0.02) || Re.MentionsInstalments().IsMatch(before + match.Value) || PerUnit().IsMatch(after))
            {
                continue;
            }

            yield return new FindingDraft(FindingKind.Verify, FindingSeverity.Serious)
            {
                Field = "price_amount",
                CurrentValue = l.PriceAmount.Value.ToString(CultureInfo.InvariantCulture),
                Params = new() { ["quote"] = match.Groups["q"].Value.Trim(), ["price"] = Re.Money(l.PriceAmount.Value) },
            };
            yield break;
        }
    }

    [GeneratedRegex(@"(?<q>\bstarting\s+(?:from|at)\b|\bstarting\s+price\b|\bprices?\s+start(?:s|ing)?(?:\s+(?:from|at))?|\bfrom(?=\s*(?:usd|us\$|\$))|\bà\s+partir\s+de\b|ابتداءً?\s+من|اعتباراً?\s+من|(?:تبدأ|يبدأ)\s+(?:الأسعار\s+)?من)\s*[:\-]?\s*(?:usd|us\$|\$|us\s*dollars?)?\s*(?<n>\d{3,10})(?!\d|%|\.\d)", RegexOptions.IgnoreCase)]
    private static partial Regex StartingFrom();

    // A price per metre is another basis ("from $2,000 per sqm").
    [GeneratedRegex(@"^\s*(?:usd|dollars?|دولار|\$)?\s*(?:/|per\s+|للمتر)\s*(?:sq|m)", RegexOptions.IgnoreCase)]
    private static partial Regex PerUnit();
}

/// <summary>
/// The English and Arabic parts of a description give different numbers for the same fact (bedrooms, size,
/// price). Which one is right needs a person.
/// </summary>
public sealed partial class LanguageMismatchRule : IListingRule
{
    public string Code => "language_mismatch";

    public int Version => 2;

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
                    Params = new()
                    {
                        ["aspect"] = aspect, ["en"] = inEnglish[0], ["ar"] = inArabic[0],
                        ["enQuote"] = en.Match(TextParts.Digits(english)).Value.Trim(), ["arQuote"] = ar.Match(TextParts.Digits(arabic)).Value.Trim(),
                    },
                    Key = aspect,
                };
            }
        }

        // Facts that are words, not numbers: each language must state one clear value, and the two must disagree. A fact
        // only one language mentions is a gap, not a contradiction. "Paint houses" in one language never becomes a claim.
        var vertical = new RealEstateVertical();
        foreach (var (aspect, claim) in new (string, Func<string, Claim?>)[] { ("type", Claims.Type), ("purpose", Claims.Purpose), ("condition", Claims.Condition), ("furnished", Claims.Furnished) })
        {
            if (claim(english) is { } e && claim(arabic) is { } a && e.Value != a.Value
                && !(aspect == "type" && (vertical.Consistent("property_type", e.Value, a.Value) || Claims.SameKind(e.Value, a.Value))))
            {
                yield return new FindingDraft(FindingKind.Verify, FindingSeverity.Serious)
                {
                    Field = "description",
                    Params = new() { ["aspect"] = aspect, ["en"] = e.Value, ["ar"] = a.Value, ["enQuote"] = e.Quote, ["arQuote"] = a.Quote },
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

/// <summary>One fact a text states, with the exact words that state it.</summary>
internal readonly record struct Claim(string Value, string Quote);

/// <summary>
/// What a text says about a property's kind, deal, condition or furnishing, English and Arabic. A claim exists only
/// when the text says one clear thing: two different kinds ("apartments and townhouses" in a project), or both "for sale"
/// and "for rent", make no claim, so a mixed text can never be a contradiction.
/// </summary>
internal static partial class Claims
{
    private static readonly (Regex Pattern, string Value)[] Types =
    [
        (new(@"(?<![\p{L}])(?:town\s?-?houses?|تاون\s?-?هاوس|تاونهاوس|تاون\s?هوم)(?![\p{L}])", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1)), "townhouse"),
        (new(@"(?<![\p{L}])(?:penthouses?|بنت\s?هاوس|بنتهاوس)(?![\p{L}])", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1)), "penthouse"),
        (new(@"(?<![\p{L}])(?:villas?|فيلا|فلل)(?![\p{L}])", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1)), "villa"),
        (new(@"(?<![\p{L}])(?:houses?|بيت|منزل)(?![\p{L}])", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1)), "house"),
        (new(@"(?<![\p{L}])(?:duplex(?:es)?|دوبلكس)(?![\p{L}])", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1)), "duplex"),
        (new(@"(?<![\p{L}])(?:apartments?|flats?|شقة|الشقة|شقق)(?![\p{L}])", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1)), "apartment"),
        (new(@"(?<![\p{L}])(?:offices?|مكتب)(?![\p{L}])", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1)), "office"),
        (new(@"(?<![\p{L}])(?:shops?|محل)(?![\p{L}])", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1)), "shop"),
    ];

    /// <summary>A house and a villa are one kind of thing for this purpose.</summary>
    public static bool SameKind(string a, string b) => a == b || (a is "house" or "villa") && (b is "house" or "villa");

    public static Claim? Type(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        text = PaintHouse().Replace(text, " ");
        var found = Types.Select(t => (t.Value, Match: t.Pattern.Match(text))).Where(x => x.Match.Success).ToList();
        return found.Select(x => x.Value).Distinct().Count() == 1 ? new Claim(found[0].Value, found[0].Match.Value) : null;
    }

    public static Claim? Purpose(string? text) =>
        One(text, [(ForSale(), "sale"), (ForRent(), "rent")]);

    public static Claim? Condition(string? text) =>
        One(text, [(UnderConstruction(), "under_construction"), (Ready(), "ready")]);

    public static Claim? Furnished(string? text) =>
        One(text, [(Unfurnished(), "unfurnished"), (Semi(), "semi_furnished"), (FurnishedYes(), "furnished")]);

    private static Claim? One(string? text, (Regex Pattern, string Value)[] options)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var found = options.Select(o => (o.Value, Match: o.Pattern.Match(text))).Where(x => x.Match.Success).ToList();
        return found.Count == 1 ? new Claim(found[0].Value, found[0].Match.Value.Trim()) : null;
    }

    [GeneratedRegex(@"paint\s*houses?", RegexOptions.IgnoreCase)]
    public static partial Regex PaintHouse();

    [GeneratedRegex(@"(?<![\p{L}])(?:town\s?-?houses?|تاون\s?-?هاوس|تاونهاوس|تاون\s?هوم)(?![\p{L}])", RegexOptions.IgnoreCase)]
    public static partial Regex Townhouse();

    [GeneratedRegex(@"(?<![\p{L}])(?:penthouses?|بنت\s?هاوس|بنتهاوس)(?![\p{L}])", RegexOptions.IgnoreCase)]
    public static partial Regex Penthouse();

    [GeneratedRegex(@"\bfor\s+sale\b|للبيع|\bà\s+vendre\b", RegexOptions.IgnoreCase)]
    private static partial Regex ForSale();

    [GeneratedRegex(@"\bfor\s+(?:rent|lease)\b|للإيجار|للايجار|للأيجار|للتأجير|\bà\s+louer\b", RegexOptions.IgnoreCase)]
    private static partial Regex ForRent();

    [GeneratedRegex(@"\bunder[\s-]+construction\b|\boff[\s-]+plan\b|قيد\s+الإنشاء|قيد\s+الانشاء|قيد\s+البناء|على\s+الخريطة", RegexOptions.IgnoreCase)]
    private static partial Regex UnderConstruction();

    [GeneratedRegex(@"\bready\s+to\s+move(?:\s+in)?\b|\bmove[\s-]+in\s+ready\b|\bready\s+for\s+(?:occupancy|living)\b|جاهزة?\s+للسكن|جاهزة?\s+للتسليم", RegexOptions.IgnoreCase)]
    private static partial Regex Ready();

    [GeneratedRegex(@"\bun-?furnished\b|\bnon-?furnished\b|غير\s+مفروشة?", RegexOptions.IgnoreCase)]
    private static partial Regex Unfurnished();

    [GeneratedRegex(@"\bsemi[\s-]?furnished\b|\bpartially\s+furnished\b|نصف\s+مفروشة?|مفروشة?\s+جزئي", RegexOptions.IgnoreCase)]
    private static partial Regex Semi();

    [GeneratedRegex(@"(?<!\b(?:un|non|semi|semi-|partially|partly)\s?-?)\b(?:fully\s+)?furnished\b|(?<!غير\s|نصف\s)مفروشة?(?!\s+جزئي)", RegexOptions.IgnoreCase)]
    private static partial Regex FurnishedYes();
}

/// <summary>Wording whose meaning a rule can't safely settle.</summary>
internal static class TextAmbiguity
{
    /// <summary>
    /// "Paint house(s)" is a slip for "penthouse(s)" unless the listing speaks of townhouses (in either language) and not
    /// of penthouses: then it may be a third thing, and nothing is changed for it.
    /// </summary>
    public static bool PaintHouse(Listing l)
    {
        var text = $"{l.Title}\n{l.Description}";
        return Claims.PaintHouse().IsMatch(text) && !Claims.Penthouse().IsMatch(text)
            && (Claims.Townhouse().IsMatch(text) || Re.Text(l, "property_type") == "townhouse");
    }
}

/// <summary>
/// Wording a person should look at: a travel time with a wrong unit ("2 mine from the beach": minutes? the text does not
/// say), "paint houses" that may not be penthouses, and a plain grammar slip ("Beautifully apartment"). Only the grammar
/// slip comes with a candidate (likely); the others ask, with no value, because the fact (a time, a kind of property) is
/// not the rule's to state.
/// </summary>
public sealed partial class TextWordingRule : IListingRule
{
    public string Code => "text_wording";

    public int Version => 1;

    public string Vertical => Re.Vertical;

    private static readonly Dictionary<string, string> Adjectives = new()
    {
        ["beautifully"] = "beautiful", ["spaciously"] = "spacious", ["luxuriously"] = "luxurious", ["elegantly"] = "elegant",
    };

    public IEnumerable<FindingDraft> Check(Listing l, CheckContext context)
    {
        var ambiguous = TextAmbiguity.PaintHouse(l);
        foreach (var (field, text) in TextParts.Texts(l))
        {
            foreach (var match in Travel().Matches(text).DistinctBy(m => m.Value.ToLowerInvariant()).Take(3))
            {
                yield return Ask(field, match.Value, "minutes");
            }

            if (ambiguous)
            {
                foreach (var match in Claims.PaintHouse().Matches(text).DistinctBy(m => m.Value.ToLowerInvariant()).Take(3))
                {
                    yield return Ask(field, match.Value, "paint_house");
                }
            }

            foreach (var match in Adverb().Matches(text).DistinctBy(m => m.Value.ToLowerInvariant()).Take(3))
            {
                var adjective = TextParts.SameCase(match.Groups["adv"].Value, Adjectives[match.Groups["adv"].Value.ToLowerInvariant()]);
                yield return TextParts.Replace(FindingKind.Likely, field, match.Value, $"{adjective} {match.Groups["noun"].Value}", new() { ["aspect"] = "grammar" });
            }
        }
    }

    private static FindingDraft Ask(string field, string quote, string aspect) =>
        new(FindingKind.Verify, FindingSeverity.Polish)
        {
            Field = field,
            CurrentValue = quote,
            Params = new() { ["quote"] = quote, ["aspect"] = aspect },
            Key = quote.ToLowerInvariant(),
        };

    // "2 mine from", "5 minuts away": a number, a near-miss of "minutes", then a distance word.
    [GeneratedRegex(@"(?<![\d.])\d{1,3}\s+(?:mines?|minuts?|minuets?|minites?)\s+(?:from|to|away|walk|drive)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Travel();

    [GeneratedRegex(@"\b(?<adv>beautifully|spaciously|luxuriously|elegantly)\s+(?<noun>apartments?|flats?|villas?|houses?|duplex|penthouses?|studio|office|shop|townhouses?|chalet)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Adverb();
}
