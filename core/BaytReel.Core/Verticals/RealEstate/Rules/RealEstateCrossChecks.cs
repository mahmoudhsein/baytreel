using System.Globalization;
using System.Text.RegularExpressions;
using BaytReel.Core.Checks;
using BaytReel.Core.Listings;

namespace BaytReel.Core.Verticals.RealEstate.Rules;

// Rules that compare what a listing's text says with what its fields say (architecture §4.8, "text against fields").
// They find the same kind of problem a reader would: "the text says 8th floor, the field says floor 2". A rule can see
// that two things disagree but rarely which one is right, so these raise Verify findings with no suggested value;
// only a detail the text states and an empty field lacks comes with a value. Listing text is data: only fixed
// patterns are matched against it.

/// <summary>Shared helpers for the cross-check rules.</summary>
internal static partial class Cross
{
    /// <summary>Within this share two numbers count as the same (rounding, a typo in the last digit of a big number).</summary>
    public const double Tolerance = 0.03;

    public static bool Close(decimal a, decimal b, double tolerance = Tolerance) =>
        a == b || (a > 0 && b > 0 && (double)(Math.Abs(a - b) / Math.Max(a, b)) <= tolerance);

    public static string Str(long value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>The title and description as one text, digits in ASCII and without thousands separators.</summary>
    public static string Text(Listing l) => TextParts.Digits($"{l.Title}\n{l.Description}");

    public static FindingDraft Check(string field, string? current, FindingSeverity severity, Dictionary<string, string> parameters) =>
        new(FindingKind.Verify, severity) { Field = field, CurrentValue = current, Params = parameters, Key = field };

    /// <summary>Edit distance counting a swap of two neighbouring letters as one step ("apartmnet" is one step from "apartment").</summary>
    public static int Distance(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++)
        {
            d[i, 0] = i;
        }

        for (var j = 0; j <= b.Length; j++)
        {
            d[0, j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                {
                    d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
                }
            }
        }

        return d[a.Length, b.Length];
    }

    /// <summary>The unit of an area as agencies write it: "175 sqm", "175 m²", "175 م²", "175 متر مربع".</summary>
    public const string AreaUnit = @"(?:sq\.?\s*m(?:eters?|etres?|trs?)?|sqms?|m2|m²|m\^2|square\s+(?:meters?|metres?)|متر(?:ا)?\s*مربع|م²|م2)";
}

/// <summary>
/// The size field against the living area the text states ("220 sqm apartment"). Differences under 3% are rounding.
/// When the text also names a terrace, garden, basement or the like, the field may be a total, so nothing is suggested
/// either way: a person looks, as for every finding of this check.
/// </summary>
public sealed partial class AreaVsTextRule : IListingRule
{
    public string Code => "area_vs_text";

    public int Version => 1;

    public string Vertical => Re.Vertical;

    public IEnumerable<FindingDraft> Check(Listing l, CheckContext context)
    {
        if (Re.Int(l, "size_sqm") is not { } size || size <= 0 || Re.PropertyType(l) == "land")
        {
            yield break;
        }

        var text = Cross.Text(l);
        var mentions = Area().Matches(text)
            .Select(m => (Value: long.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture), Other: Other().IsMatch(Around(text, m))))
            .Where(m => m.Value >= 10)
            .ToList();
        var own = mentions.Where(m => !m.Other).Select(m => m.Value).Distinct().ToList();

        // Nothing about the unit itself, the field matches something the text says, or the field is the sum of the parts.
        if (own.Count == 0 || mentions.Any(m => Cross.Close(m.Value, size)) || Cross.Close(mentions.Select(m => m.Value).Distinct().Sum(), size))
        {
            yield break;
        }

        yield return Cross.Check("attributes.size_sqm", Cross.Str(size), FindingSeverity.Serious, new()
        {
            ["field"] = Cross.Str(size),
            ["text"] = Cross.Str(own[0]),
            ["other"] = mentions.Any(m => m.Other) ? "true" : "false",
        });
    }

    private static string Around(string text, Match m) =>
        text[Math.Max(0, m.Index - 25)..Math.Min(text.Length, m.Index + m.Length + 25)];

    [GeneratedRegex(@"(?<![\d.])(?<n>\d+)\s*" + Cross.AreaUnit, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Area();

    // Other areas that may be part of a total: land, garden, terrace, roof, basement, balcony, "total".
    [GeneratedRegex(@"\b(?:land|plot|garden|terrace|roof(?:top)?|basement|balcon(?:y|ies)|yard|total|overall|storage)\b|أرض|ارض|حديقة|تراس|سطح|قبو|بدروم|شرفة|إجمالي|اجمالي|مستودع", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Other();
}

/// <summary>Bathrooms and bedrooms the description states, against the fields.</summary>
public sealed partial class CountsVsTextRule : IListingRule
{
    public string Code => "counts_vs_text";

    public int Version => 1;

    public string Vertical => Re.Vertical;

    public IEnumerable<FindingDraft> Check(Listing l, CheckContext context)
    {
        // A title's bedroom count is checked by details_contradict; here only the description speaks for bedrooms.
        var all = Cross.Text(l);
        if (Re.Int(l, "bedrooms") is { } bedrooms
            && BedroomCount.Read(l.Description) is { } bedroomReading && bedroomReading.Total != bedrooms)
        {
            // A separately qualified count in the title may explain the description's shorthand.
            if (!BedroomCount.MentionsMaster(l.Title) || BedroomCount.Read(l.Title)?.Total == bedroomReading.Total)
            {
                yield return Cross.Check("attributes.bedrooms", Cross.Str(bedrooms), FindingSeverity.Serious, new()
                {
                    ["field"] = Cross.Str(bedrooms), ["text"] = Cross.Str(bedroomReading.Total), ["what"] = "bedrooms",
                });
            }
        }

        foreach (var draft in One("attributes.bathrooms", "bathrooms", all, Bathrooms()))
        {
            yield return draft;
        }

        IEnumerable<FindingDraft> One(string field, string name, string text, Regex pattern)
        {
            if (Re.Int(l, name) is not { } value)
            {
                yield break;
            }

            var stated = pattern.Matches(text).Select(m => int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture)).Distinct().ToList();
            if (stated.Count == 1 && stated[0] != value && stated[0] is > 0 and < 50)
            {
                yield return Cross.Check(field, Cross.Str(value), FindingSeverity.Serious, new()
                {
                    ["field"] = Cross.Str(value),
                    ["text"] = stated[0].ToString(CultureInfo.InvariantCulture),
                    ["what"] = name,
                });
            }
        }
    }


    [GeneratedRegex(@"(?<![\d.])(?<n>\d{1,2})\s*-?\s*(?:bath(?:room)?s?|wcs?)\b|(?<![\d.])(?<n>\d{1,2})\s*حمام(?:ات)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Bathrooms();
}

/// <summary>The place the title says the listing is in ("Office for rent in Antelias"), against the location field.</summary>
public sealed partial class LocationVsTitleRule : IListingRule
{
    public string Code => "location_vs_title";

    public int Version => 2;

    public string Vertical => Re.Vertical;

    /// <summary>Spellings of one place, in English and Arabic: the same place whichever is written.</summary>
    private static readonly string[][] Aliases =
    [
        ["beirut", "بيروت"], ["jounieh", "jouniyeh", "جونيه", "جونية"], ["broumana", "broummana", "brummana", "برمانا"],
        ["batroun", "البترون"], ["byblos", "jbeil", "jubail", "جبيل"], ["dbayeh", "dbaye", "ضبية"], ["antelias", "انطلياس"],
        ["jal el dib", "jal eddib", "جل الديب"], ["zalka", "زلقا"], ["achrafieh", "ashrafieh", "الأشرفية", "الاشرفية"],
        ["hamra", "الحمرا"], ["verdun", "فردان"], ["sin el fil", "سن الفيل"], ["jbeil", "جبيل"], ["sodeco", "سوديكو"],
    ];

    private static readonly HashSet<string> Generic = new(["lebanon", "mount lebanon", "the", "north", "south", "town", "area", "city", "center", "centre"]);

    // Build the catalog's location vocabulary once per check run (not once per listing). Contexts expire with their run.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CheckContext, HashSet<string>> KnownPlaces = new();

    private static IEnumerable<string> LocationParts(string location) =>
        location.Split([',', '-', '/', '|', '،'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(Norm).Where(s => s.Length > 0);

    public IEnumerable<FindingDraft> Check(Listing l, CheckContext context)
    {
        if (string.IsNullOrWhiteSpace(l.Location) || string.IsNullOrWhiteSpace(l.Title))
        {
            yield break;
        }

        // A catch-all region is incomplete rather than contradictory. VagueLocationRule already handles it.
        if (l.Location.TrimStart().StartsWith("Other in ", StringComparison.OrdinalIgnoreCase))
        {
            yield break;
        }

        var segments = LocationParts(l.Location).ToList();
        var known = KnownPlaces.GetValue(context, ctx => ctx.Active.Select(x => x.Location).OfType<string>()
            .SelectMany(LocationParts).Where(p => !p.StartsWith("other in ", StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal));
        // REF is a reference, not part of the place. A title may end with "in Ain Saade REF#PH131156".
        var title = ReferenceTail().Replace(l.Title, " / ");
        foreach (Match m in InTitle().Matches(title))
        {
            var place = Norm(m.Groups["p"].Value);
            if (place.Length < 4 || Generic.Contains(place))
            {
                continue;
            }

            var arabic = TextParts.Arabic().IsMatch(place);
            var comparable = segments.Where(s => TextParts.Arabic().IsMatch(s) == arabic || Group(s) is not null).ToList();
            if (comparable.Count == 0 || comparable.Any(s => Same(place, s)))
            {
                continue;
            }

            // "in Vintage Building" and similar phrases are not proof of a different area. Only flag a candidate
            // that is a known place (alias list or agency catalog). Prefer no finding over an ungrounded warning.
            if (Group(place) is null && !known.Contains(place))
            {
                continue;
            }

            yield return Cross.Check("location", l.Location, FindingSeverity.Serious, new() { ["place"] = m.Groups["p"].Value.Trim(), ["location"] = l.Location });
            yield break;
        }
    }

    private static string Norm(string value) =>
        new string(value.ToLowerInvariant().Select(c => char.IsLetter(c) || c == ' ' ? c : ' ').ToArray()).Replace("  ", " ", StringComparison.Ordinal).Trim();

    private static int? Group(string value) => Array.FindIndex(Aliases, g => g.Contains(value)) is var i and >= 0 ? i : null;

    private static bool Same(string place, string segment)
    {
        if (segment.Contains(place, StringComparison.Ordinal) || place.Contains(segment, StringComparison.Ordinal))
        {
            return true;
        }

        if (Group(place) is { } a && Group(segment) is { } b)
        {
            return a == b;
        }

        // "Ain Remaneh" and "Ain El Remmaneh": optional transliterated article plus spelling variation.
        // Preserve the existing spelling tolerance for known components.
        return Cross.Distance(WithoutArticles(place), WithoutArticles(segment)) <= 2;
    }

    private static string WithoutArticles(string value) =>
        string.Join(" ", value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w is not "el" and not "al"));

    [GeneratedRegex(@"\bREF\s*#?\s*[A-Z]{1,8}\s*\d{2,}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReferenceTail();

    [GeneratedRegex(@"\b(?:in|at)\s+(?<p>[A-Z][\p{L}'’\-]+(?:\s+(?:el|al|el-|al-|[A-Z])[\p{L}'’\-]*){0,2})|(?:^|\s)في\s+(?<p>[؀-ۿ]+(?:\s+[؀-ۿ]+)?)", RegexOptions.CultureInvariant)]
    private static partial Regex InTitle();
}

/// <summary>The property type the title names ("House for Rent", "Restaurant"), against the type field.</summary>
public sealed partial class TypeVsTitleRule : IListingRule
{
    public string Code => "type_vs_title";

    public int Version => 1;

    public string Vertical => Re.Vertical;

    private static readonly (Regex Pattern, string Type)[] Words =
    [
        (Word(@"villas?|فيلا"), "villa"), (Word(@"house|houses|بيت|منزل"), "house"), (Word(@"duplex(?:es)?|dublex|دوبلكس"), "duplex"),
        (Word(@"triplex"), "triplex"), (Word(@"penthouses?|بنتهاوس"), "penthouse"), (Word(@"studios?|ستوديو"), "studio"),
        (Word(@"chalets?|شاليه"), "chalet"), (Word(@"offices?|مكتب|مكاتب"), "office"), (Word(@"shops?|محل|محلات"), "shop"),
        (Word(@"warehouses?|مستودع"), "warehouse"), (Word(@"restaurants?|مطعم"), "restaurant"), (Word(@"land|lands|plot|أرض|ارض"), "land"),
        (Word(@"apartments?|flats?|شقة|شقق"), "apartment"),
    ];

    private static Regex Word(string alternatives) =>
        new(@"(?<![\p{L}])(?:" + alternatives + @")(?![\p{L}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    public IEnumerable<FindingDraft> Check(Listing l, CheckContext context)
    {
        if (Re.Text(l, "property_type") is not { } type || string.IsNullOrWhiteSpace(l.Title))
        {
            yield break;
        }

        var named = Words.Where(w => w.Pattern.IsMatch(l.Title)).Select(w => w.Type).Distinct().ToList();
        // Two types in a title ("apartment with land") say nothing certain; neither does a more specific kind of the same thing.
        if (named.Count != 1 || named[0] == type || new RealEstateVertical().ConsistentWithText(type, named[0], l.Title)
            || (named[0] is "house" or "villa" && type is "house" or "villa"))
        {
            yield break;
        }

        yield return Cross.Check("attributes.property_type", type, FindingSeverity.Serious, new() { ["title"] = named[0], ["type"] = type });
    }
}

/// <summary>The price the description states ("Price: USD 240,000"), against the price field.</summary>
public sealed partial class PriceVsTextRule : IListingRule
{
    public string Code => "price_vs_text";

    public int Version => 1;

    public string Vertical => Re.Vertical;

    public IEnumerable<FindingDraft> Check(Listing l, CheckContext context)
    {
        if (l.PriceAmount is not > 0 || string.IsNullOrWhiteSpace(l.Description) || l.DealType is null)
        {
            yield break;
        }

        // Instalments and down payments quote other numbers; those have their own check.
        var text = TextParts.Digits(l.Description);
        if (Re.MentionsInstalments().IsMatch(text))
        {
            yield break;
        }

        var price = l.PriceAmount.Value;
        var stated = Priced().Matches(text).Select(m => long.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture)).Where(n => n >= 100).Distinct().ToList();
        if (stated.Count == 0 || stated.Any(n => Cross.Close(n, price, 0.02)))
        {
            yield break;
        }

        // A rent quoted for another period (a month against a year) is the same rent.
        if (l.DealType == "rent" && stated.Any(n => Math.Abs((double)n / price - 12) <= 0.3 || Math.Abs(price / (double)n - 12) <= 0.3))
        {
            yield break;
        }

        yield return Cross.Check("price_amount", Cross.Str(price), FindingSeverity.Serious, new() { ["field"] = Re.Money(price), ["text"] = Re.Money(stated[0]) });
    }

    // "Price: $240,000", "priced at USD 240000", "السعر: 240000 دولار" (digits already plain).
    [GeneratedRegex(@"(?:\bprice[d]?(?:\s+(?:at|is))?|\basking(?:\s+price)?|السعر)\s*[:\-]?\s*(?:usd|us\$|\$|us\s*dollars?)?\s*(?<n>\d{3,10})(?![\d%.])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Priced();
}

/// <summary>
/// Details the text states plainly while the field is empty: land area, parking spaces, furnishing. The text is the
/// proof, so the value comes with the finding (the review shows where it was read from).
/// </summary>
public sealed partial class DetailsOnlyInTextRule : IListingRule
{
    public string Code => "detail_in_text";

    public int Version => 1;

    public string Vertical => Re.Vertical;

    public IEnumerable<FindingDraft> Check(Listing l, CheckContext context)
    {
        var text = Cross.Text(l);
        var type = Re.PropertyType(l);

        if (type != "land" && Re.Int(l, "land_sqm") is null && context.Carries(l, "attributes.land_sqm") && One(Land(), text) is { } land)
        {
            yield return Draft("attributes.land_sqm", land.Value, land.Quote);
        }

        if (Re.Int(l, "parking_spaces") is null && context.Carries(l, "attributes.parking_spaces") && ParkingIn(text) is { } parking)
        {
            yield return Draft("attributes.parking_spaces", parking.Value, parking.Quote);
        }

        if (Re.Text(l, "furnished") is null && context.Carries(l, "attributes.furnished") && Furnishing(text) is { } furnished)
        {
            yield return Draft("attributes.furnished", furnished.Value, furnished.Quote);
        }

        static FindingDraft Draft(string field, string value, string quote) => new(FindingKind.Likely, FindingSeverity.Missing)
        {
            Field = field,
            SuggestedValue = value,
            Params = new() { ["quote"] = quote },
            Key = field,
        };
    }

    /// <summary>The one number the text gives for the pattern; none when it gives none or several.</summary>
    private static (string Value, string Quote)? One(Regex pattern, string text)
    {
        var matches = pattern.Matches(text).DistinctBy(m => m.Groups["n"].Value).ToList();
        return matches.Count == 1 ? (matches[0].Groups["n"].Value, matches[0].Value.Trim()) : null;
    }

    /// <summary>Assigned parking only. Repeated descriptions of one count are fine; competing counts/groups are not.</summary>
    internal static (string Value, string Quote)? ParkingIn(string text)
    {
        var matches = Parking().Matches(text)
            .Where(m => !VisitorParking().IsMatch(m.Value))
            .ToList();
        var counts = matches.Select(m => m.Groups["n"].Success ? m.Groups["n"].Value : "1").Distinct().ToList();
        if (counts.Count != 1)
        {
            return null;
        }

        // Identical numbers can still describe separate groups (2 underground plus 2 facing the shop).
        if (matches.Any(m => UndergroundParking().IsMatch(m.Value)) && matches.Any(m => FacingParking().IsMatch(m.Value)))
        {
            return null;
        }

        return int.TryParse(counts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is >= 0 and <= 100
            ? (n.ToString(CultureInfo.InvariantCulture), matches[0].Value.Trim())
            : null;
    }

    /// <summary>Read the whole claim: "almost furnished", "شبه مفروشة", and alternatives aren't fully furnished.</summary>
    internal static (string Value, string Quote)? Furnishing(string text)
    {
        if (OptionalFurnishing().IsMatch(text))
        {
            return null;
        }

        var matches = FurnishingClaim().Matches(text)
            .Select(m => (Value: m.Groups["semi"].Success ? "semi_furnished" : m.Groups["none"].Success ? "unfurnished" : "furnished",
                Quote: m.Value.Trim()))
            .ToList();
        return matches.Select(m => m.Value).Distinct().Count() == 1 ? matches[0] : null;
    }

    [GeneratedRegex(@"(?<![\d.])(?<n>\d+)\s*" + Cross.AreaUnit + @"\s*(?:of\s+)?(?:land|plot)\b|\b(?:land|plot)(?:\s+area)?(?:\s+of)?\s*[:\-]?\s*(?<n>\d+)\s*" + Cross.AreaUnit + @"|أرض\s+مساحتها\s+(?<n>\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Land();

    [GeneratedRegex(@"(?<![\d.])(?<n>\d{1,3})\s*(?:(?:covered|outdoor|underground|indoor|assigned|dedicated|private|visitor'?s?|visitors'?)\s+)*(?:car\s+)?(?:parkings?|garage)(?:\s+(?:spaces?|spots?|lots?|places?))?(?:\s+(?:underground|facing|for\s+visitors?))?\b|\b(?:parking(?:\s+space)?\s+(?:for|fits?|accommodates?)\s+(?:up\s+to\s+)?)(?<n>\d{1,3})\s+cars?\b|\bparking(?:\s+(?:spots?|spaces?))?\s*[:=]?\s+(?<n>\d{1,3})\b(?!\s*(?:sqm|m²|m2|bedrooms?|bathrooms?))|\b(?:a|one)\s+private\s+parking\s+(?:space|spot)\b|(?<![\d.])(?<n>\d{1,3})\s*مواقف(?:\s+للزوار)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Parking();

    [GeneratedRegex(@"\bvisitors?\b|للزوار", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VisitorParking();

    [GeneratedRegex(@"\bunderground\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UndergroundParking();

    [GeneratedRegex(@"\bfacing\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FacingParking();

    [GeneratedRegex(@"(?<none>\b(?:un-?furnished|non-?furnished|not\s+furnished)\b|غير\s+مفروشة?)|(?<semi>\b(?:semi[\s-]?furnished|(?:almost|partially|partly)\s+furnished)\b|(?:نصف|شبه)\s+مفروشة?|مفروشة?\s+جزئي(?:ا|اً|ّاً)?)|(?<yes>\b(?:fully\s+)?furnished\b|\bwith\s+(?:(?:new|elegant|modern|tasteful|high-end|decorations?|and)\s+){0,6}furniture\b|مفروشة?)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FurnishingClaim();

    [GeneratedRegex(@"\b(?:also\s+available|option(?:al)?(?:ly)?|can\s+be\s+(?:rented|sold)|upon\s+request|on\s+request)\b[^.!?\r\n]{0,55}\bfurnished\b|\bfurnished\b[^.!?\r\n]{0,20}\b(?:optional|upon\s+request|on\s+request)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OptionalFurnishing();

}

/// <summary>
/// Two explicit, incompatible claims about the same attribute of one listing: the deal (sale or rent), the kind of
/// property, its condition, furnishing, bedrooms or area, made by its title, the start of its description and its fields.
/// It shows both passages and asks; no source wins and nothing is suggested. Missing is never a conflict, a text that
/// names several kinds or both deals makes no claim, other areas (a terrace next to the internal area) are no second
/// figure, and a project (several units) is skipped. Facts the fields already compare with the title or the
/// description (<c>type_vs_title</c>, <c>details_contradict</c>, <c>area_vs_text</c>, <c>counts_vs_text</c>) are not raised twice.
/// </summary>
public sealed partial class FactConflictRule : IListingRule
{
    public string Code => "fact_conflict";

    public int Version => 1;

    public string Vertical => Re.Vertical;

    public IEnumerable<FindingDraft> Check(Listing l, CheckContext context)
    {
        if (Re.IsProject(l) || string.IsNullOrWhiteSpace(l.Title) || string.IsNullOrWhiteSpace(l.Description))
        {
            yield break;
        }

        // The start of the description speaks for the unit; later lines mention neighbours, other units, the area.
        var lead = TextParts.Lines().Split(l.Description.Trim())[0];
        lead = lead[..Math.Min(lead.Length, 250)];
        var title = l.Title;

        // Purpose: a field set by the site against the words, and title against description.
        if (Claims.Purpose(title) is { } tp && Claims.Purpose(lead) is { } dp && tp.Value != dp.Value)
        {
            yield return Conflict("purpose", "deal_type", l.DealType, "title", tp.Quote, "description", dp.Quote);
        }
        else if (l.DealType is { } deal && (Claims.Purpose(title) ?? Claims.Purpose(lead)) is { } said && said.Value != deal)
        {
            var source = Claims.Purpose(title) is not null ? "title" : "description";
            yield return Conflict("purpose", "deal_type", deal, "field", deal, source, said.Quote);
        }

        // Type: the description against the title or the field (the title against the field is type_vs_title).
        if (Claims.Type(lead) is { } dt)
        {
            var titleType = Claims.Type(title);
            var fieldType = Re.Text(l, "property_type");
            var vertical = new RealEstateVertical();
            if (titleType is { } tt && tt.Value != dt.Value && !Compatible(vertical, tt.Value, dt.Value, title, lead))
            {
                yield return Conflict("type", "attributes.property_type", fieldType, "title", tt.Quote, "description", dt.Quote);
            }
            else if (titleType is null && fieldType is { } ft && !Compatible(vertical, ft, dt.Value, null, lead))
            {
                yield return Conflict("type", "attributes.property_type", ft, "field", ft, "description", dt.Quote);
            }
        }

        // Condition and furnishing: title against description (a field against the words is details_contradict).
        foreach (var (aspect, field, claim) in new (string, string, Func<string, Claim?>)[]
        {
            ("condition", "attributes.condition", Claims.Condition), ("furnished", "attributes.furnished", Claims.Furnished),
        })
        {
            if (claim(title) is { } a && claim(l.Description) is { } b && a.Value != b.Value)
            {
                yield return Conflict(aspect, field, Re.Text(l, aspect), "title", a.Quote, "description", b.Quote);
            }
        }

        // Bedrooms: the title's count against the description's (each must give exactly one number).
        if (!BedroomCount.MentionsMaster(title) && !BedroomCount.MentionsMaster(l.Description)
            && BedroomCount.Read(title) is { } fromTitle && BedroomCount.Read(l.Description) is { } fromText
            && fromTitle.Total != fromText.Total)
        {
            yield return Conflict("bedrooms", "attributes.bedrooms", Re.Int(l, "bedrooms")?.ToString(CultureInfo.InvariantCulture), "title", fromTitle.Quote, "description", fromText.Quote);
        }

        // Area: the title's own area against the description's own area (a terrace or garden is not a second figure).
        if (Re.PropertyType(l) != "land")
        {
            var inTitle = Own(TextParts.Digits(title));
            var inText = Own(TextParts.Digits(l.Description));
            if (inTitle.Count == 1 && inText.Count > 0 && !inText.Any(x => Cross.Close(x.Value, inTitle[0].Value)))
            {
                yield return Conflict("area", "attributes.size_sqm", Re.Int(l, "size_sqm")?.ToString(CultureInfo.InvariantCulture), "title", inTitle[0].Quote, "description", inText[0].Quote);
            }
        }
    }

    private static bool Compatible(RealEstateVertical vertical, string a, string b, string? aText, string bText) =>
        a == b || Claims.SameKind(a, b) || vertical.ConsistentWithText(a, b, bText)
        || (aText is not null && vertical.ConsistentWithText(b, a, aText));


    private static List<(long Value, string Quote)> Own(string text) =>
        Area().Matches(text)
            .Where(m => !OtherArea().IsMatch(text[Math.Max(0, m.Index - 25)..Math.Min(text.Length, m.Index + m.Length + 25)]))
            .Select(m => (Value: long.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture), Quote: m.Value.Trim()))
            .Where(m => m.Value >= 10).DistinctBy(m => m.Value).ToList();

    private static FindingDraft Conflict(string aspect, string field, string? current, string firstSource, string firstText, string secondSource, string secondText) =>
        new(FindingKind.Verify, FindingSeverity.Serious)
        {
            Field = field,
            CurrentValue = current,
            Params = new() { ["aspect"] = aspect, ["a"] = firstSource, ["aText"] = firstText, ["b"] = secondSource, ["bText"] = secondText },
            Key = aspect,
        };


    [GeneratedRegex(@"(?<![\d.])(?<n>\d+)\s*" + Cross.AreaUnit, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Area();

    [GeneratedRegex(@"\b(?:land|plot|garden|terrace|roof(?:top)?|basement|balcon(?:y|ies)|yard|total|overall|storage)\b|أرض|ارض|حديقة|تراس|سطح|قبو|بدروم|شرفة|إجمالي|اجمالي|مستودع", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OtherArea();
}
