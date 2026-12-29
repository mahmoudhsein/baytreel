using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using BaytReel.Core.Checks;
using BaytReel.Core.Listings;

namespace BaytReel.Core.Verticals.RealEstate.Rules;

/// <summary>Shared helpers for the real-estate rules.</summary>
internal static partial class Re
{
    public const string Vertical = RealEstateVertical.VerticalId;

    public static long? Int(Listing l, string name) =>
        l.Attributes.TryGetValue(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : null;

    public static string? Text(Listing l, string name) =>
        l.Attributes.TryGetValue(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>The property type, from the attribute or else the category text.</summary>
    public static string? PropertyType(Listing l)
    {
        if (Text(l, "property_type") is { } type)
        {
            return type;
        }

        var category = l.Category?.ToLowerInvariant() ?? "";
        // "Commercial" is the generic site type: a specific one in the category or the title ("Warehouse") wins over it.
        return RealEstateVertical.PropertyTypes.FirstOrDefault(t => t != "commercial" && category.Contains(t, StringComparison.Ordinal))
            ?? TypeInTitle(l.Title)
            ?? (category.Contains("commercial", StringComparison.Ordinal) ? "commercial" : null);
    }

    /// <summary>
    /// The type a title names ("Warehouse for rent in Dekwaneh"), only when it names exactly one: a title naming
    /// several ("Shop with apartment above") is left unresolved rather than guessed.
    /// </summary>
    public static string? TypeInTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var found = RealEstateVertical.PropertyTypes
            .Where(t => t is not ("other" or "commercial") && Regex.IsMatch(title, $@"\b{t}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200)))
            .ToList();
        return found.Count == 1 ? found[0] : null;
    }

    /// <summary>Types where bedrooms are expected.</summary>
    public static bool IsResidential(string? type) =>
        type is "apartment" or "duplex" or "triplex" or "penthouse" or "loft" or "villa" or "house" or "townhouse" or "chalet";

    public static string Money(long amount) => amount.ToString("N0", CultureInfo.InvariantCulture);

    public static Dictionary<string, JsonElement> Evidence(params (string Key, object Value)[] items) =>
        items.ToDictionary(i => i.Key, i => JsonSerializer.SerializeToElement(i.Value));

    // Title words as agencies write them (English, Arabic, and the French words common in Lebanese listings).
    // Recognising them in incoming text is not a UI language. Listing text is data only; these are fixed lists.
    // "location" alone is English for a place ("prime location"), so only "en location" / "à la location" count.
    [GeneratedRegex(@"\bfor\s+rent\b|\brental\b|\bà\s+louer\b|\b(?:en|à\s+la)\s+location\b|للإيجار|للايجار|ايجار|إيجار", RegexOptions.IgnoreCase)]
    public static partial Regex SaysRent();

    [GeneratedRegex(@"\bfor\s+sale\b|\bà\s+vendre\b|للبيع", RegexOptions.IgnoreCase)]
    public static partial Regex SaysSale();

    [GeneratedRegex(@"\binstal(l)?ments?\b|\bdown\s*payment\b|\bmonthly\s+payments?\b|\bfacilit(ies|é|és)\b|\bversements?\b|\bacompte\b|تقسيط|أقساط|اقساط|دفعة\s*أولى|دفعة\s*اولى|\bta2sit\b|\btaksit\b", RegexOptions.IgnoreCase)]
    public static partial Regex MentionsInstalments();

    /// <summary>
    /// A project that sells several units ("Under-construction apartments for sale", "units starting from"): no single
    /// bedroom count or size describes it, so nothing built from those fields may be stated about it.
    /// </summary>
    public static bool IsProject(Listing l) => ProjectWords().IsMatch($"{l.Title}\n{(l.Description is { Length: > 300 } d ? d[..300] : l.Description)}");

    [GeneratedRegex(@"\b(?:apartments|duplexes|villas|offices|shops|townhouses|studios|units)\b|\bstarting\s+from\b|\bproject\b|\bresidences\b|مشروع|ابتداء|شقق|وحدات", RegexOptions.IgnoreCase, 1000)]
    private static partial Regex ProjectWords();

    [GeneratedRegex(@"\bREF\s*[#:.]?\s*#?\s*([A-Z]{1,4}\d{3,})", RegexOptions.IgnoreCase)]
    public static partial Regex RefInText();
}

/// <summary>A sale priced like a monthly rent, or a rent priced like a sale.</summary>
public sealed class DealTypePriceRule : IListingRule
{
    public string Code => "deal_type_price";

    public int Version => 1;

    public string Vertical => Re.Vertical;

    public IEnumerable<FindingDraft> Check(Listing l, CheckContext context)
    {
        if (l.PriceAmount is not { } price || price <= 0 || l.DealType is null || Re.PropertyType(l) == "land")
        {
            yield break;
        }

        var textDeal = PriceMeaning.Deal(l.Title, l.Description);

        var title = l.Title ?? "";
        if (l.DealType == "sale" && price < context.Options.SaleMinPrice)
        {
            // The title saying "for rent" proves it; otherwise it might be a per-m² or instalment price (other rules).
            var proven = textDeal == "rent";
            yield return new FindingDraft(proven ? FindingKind.Confirmed : FindingKind.Likely, FindingSeverity.Serious)
            {
                Field = "deal_type",
                CurrentValue = "sale",
                SuggestedValue = price <= context.Options.RentMaxPrice ? "rent" : null,
                Params = new() { ["price"] = Re.Money(price), ["threshold"] = Re.Money(context.Options.SaleMinPrice) },
                Evidence = Re.Evidence(("titleSaysRent", proven)),
            };
        }
        else if (l.DealType == "rent" && price > context.Options.RentMaxPrice)
        {
            var proven = textDeal == "sale";
            yield return new FindingDraft(proven ? FindingKind.Confirmed : FindingKind.Likely, FindingSeverity.Serious)
            {
                Field = "deal_type",
                CurrentValue = "rent",
                SuggestedValue = "sale",
                Params = new() { ["price"] = Re.Money(price), ["threshold"] = Re.Money(context.Options.RentMaxPrice) },
                Evidence = Re.Evidence(("titleSaysSale", proven)),
            };
        }
    }
}

/// <summary>
/// A sale price that may be the price per m² (price × size would be a normal price). The title and description
/// decide first: wording like "$7,500 per sqm" next to the price proves it (`confirmed`, with the total suggested),
/// wording that calls the figure the total ("total price") means nothing is raised, and with no wording the number
/// alone only asks a person to check (`verify`, no suggested value): a small price over a big size is common for
/// land and a good deal alike.
/// </summary>
public sealed partial class PricePerSqmRule : IListingRule
{
    public string Code => "price_per_sqm";

    public int Version => 2;

    public string Vertical => Re.Vertical;

    /// <summary>How far from the price's digits the wording may be to count as describing it.</summary>
    private const int Near = 30;

    public IEnumerable<FindingDraft> Check(Listing l, CheckContext context)
    {
        if (l.DealType != "sale" || l.PriceAmount is not { } price || Re.Int(l, "size_sqm") is not { } size
            || price is < 200 or > 10_000 || size < 20)
        {
            yield break;
        }

        var text = $"{l.Title}\n{l.Description}";
        var (before, after) = Around(text, price);
        var perSqm = Wording(PerSqm(), before, after);
        var total = Wording(Total(), before, after);
        var perSqmWording = perSqm is not null && total is null;
        // "Total price" anywhere, and nothing saying per metre anywhere: the figure is the total.
        if (total is not null && perSqm is null || Total().IsMatch(text) && !PerSqm().IsMatch(text))
        {
            yield break;
        }

        var parameters = new Dictionary<string, string> { ["price"] = Re.Money(price), ["size"] = size.ToString(CultureInfo.InvariantCulture), ["total"] = Re.Money(price * size) };
        if (perSqmWording)
        {
            parameters["basis"] = "text";
            parameters["quote"] = perSqm!;
            yield return new FindingDraft(FindingKind.Confirmed, FindingSeverity.Serious)
            {
                Field = "price_amount",
                CurrentValue = price.ToString(CultureInfo.InvariantCulture),
                SuggestedValue = (price * size).ToString(CultureInfo.InvariantCulture),
                Params = parameters,
                Evidence = Re.Evidence(("matched", perSqm!)),
            };
            yield break;
        }

        parameters["basis"] = "numbers";
        yield return new FindingDraft(FindingKind.Verify, FindingSeverity.Serious)
        {
            Field = "price_amount",
            CurrentValue = price.ToString(CultureInfo.InvariantCulture),
            Params = parameters,
        };
    }

    /// <summary>The text just before and just after the price's digits ("7,500", "7500", "7 500"); empty when it isn't in the text.</summary>
    private static (string Before, string After) Around(string text, long price)
    {
        var digits = price.ToString(CultureInfo.InvariantCulture);
        var at = Number().Matches(text).FirstOrDefault(m => new string(m.Value.Where(char.IsAsciiDigit).ToArray()) == digits);
        if (at is null)
        {
            return ("", "");
        }

        return (text[Math.Max(0, at.Index - Near)..at.Index], text[(at.Index + at.Length)..Math.Min(text.Length, at.Index + at.Length + Near)]);
    }

    /// <summary>The wording right next to the price: no other figure between them ("$7,500 per sqm", "per meter: 7,500").</summary>
    private static string? Wording(Regex pattern, string before, string after)
    {
        var next = pattern.Match(after);
        if (next.Success && !after[..next.Index].Any(char.IsAsciiDigit))
        {
            return next.Value.Trim();
        }

        var previous = pattern.Matches(before).LastOrDefault();
        return previous is not null && !before[(previous.Index + previous.Length)..].Any(char.IsAsciiDigit) ? previous.Value.Trim() : null;
    }

    [GeneratedRegex(@"\d[\d,. ]*\d|\d")]
    private static partial Regex Number();

    // Price said per square metre: "per sqm", "/m2", "a meter", "price per meter", "$X/sqm", "للمتر", "سعر المتر".
    [GeneratedRegex(@"(?:\bper|/|\ba|\beach)\s*(?:sq\.?\s*m(?:et(?:er|re)s?)?|sqm|sq\.?\s*met(?:er|re)s?|m2|m²|square\s*met(?:er|re)s?|met(?:er|re)s?)\b|\bprice\s+(?:per|for\s+(?:each|one|1))\s+(?:sq|m|square|met)|للمتر|سعر\s+المتر|بالمتر|/\s*متر", RegexOptions.IgnoreCase, 1000)]
    private static partial Regex PerSqm();

    // The figure called the total: "total price", "السعر الإجمالي", "for the whole land".
    [GeneratedRegex(@"\btotal\s+(?:price|amount|cost)|\bprice\s*(?:is\s*)?total\b|\bwhole\s+(?:land|plot|property)|\bfull\s+price|الإجمالي|الاجمالي|السعر\s+الكلي|للعقار\s+كاملا?", RegexOptions.IgnoreCase, 1000)]
    private static partial Regex Total();
}

/// <summary>The price is an instalment or down payment: far below its group and the text says so.</summary>
public sealed class InstalmentPriceRule : IListingRule
{
    public string Code => "instalment_price";

    public int Version => 1;

    public string Vertical => Re.Vertical;

    public IEnumerable<FindingDraft> Check(Listing l, CheckContext context)
    {
        if (l.DealType != "sale" || l.PriceAmount is not { } price
            || !context.Prices.TryGetValue(CheckContext.GroupKey(l), out var group) || group.Count < context.Options.MinGroupSize
            || price >= group.Median * 0.3)
        {
            yield break;
        }

        var match = Re.MentionsInstalments().Match($"{l.Title} {l.Description}");
        if (!match.Success)
        {
            yield break;
        }

        yield return new FindingDraft(FindingKind.Likely, FindingSeverity.Serious)
        {
            Field = "price_amount",
            CurrentValue = price.ToString(CultureInfo.InvariantCulture),
            Params = new() { ["price"] = Re.Money(price), ["median"] = Re.Money((long)group.Median) },
            Evidence = Re.Evidence(("matched", match.Value), ("groupMedian", group.Median)),
        };
    }
}

/// <summary>
/// Price per m² far outside its group (location × category × deal type), by a factor a typo or a price per m² gives
/// (<see cref="CheckOptions.OutlierMinRatio"/>); a price that merely looks high or low is not a mistake.
/// </summary>
public sealed class PriceOutlierRule : IListingRule
{
    public string Code => "price_outlier";

    public int Version => 1;

    public string Vertical => Re.Vertical;

    public IEnumerable<FindingDraft> Check(Listing l, CheckContext context)
    {
        if (l.PriceAmount is not { } price || Re.Int(l, "size_sqm") is not { } size || size <= 0
            || !context.PricePerSize.TryGetValue(CheckContext.GroupKey(l), out var group)
            || group.Count < context.Options.MinGroupSize || group.Mad <= 0)
        {
            yield break;
        }

        var perSqm = (double)price / size;
        var limit = context.Options.OutlierMadFactor * group.Mad;
        var ratio = perSqm / group.Median;
        if (Math.Abs(perSqm - group.Median) <= limit
            || (ratio < context.Options.OutlierMinRatio && ratio > 1 / context.Options.OutlierMinRatio))
        {
            yield break;
        }

        yield return new FindingDraft(FindingKind.Likely, FindingSeverity.Serious)
        {
            Field = "price_amount",
            CurrentValue = price.ToString(CultureInfo.InvariantCulture),
            Params = new()
            {
                ["perSqm"] = Re.Money((long)perSqm),
                ["median"] = Re.Money((long)group.Median),
                ["direction"] = perSqm > group.Median ? "high" : "low",
            },
            Evidence = Re.Evidence(("groupSize", group.Count), ("mad", group.Mad)),
        };
    }
}

/// <summary>
/// Key fields missing for the category. Floor requirements depend on the property's use:
/// ordinary units inside buildings need a floor; shops, generic commercial properties and land do not.
/// A penthouse only needs a missing-floor suggestion when its text states an actual floor.
/// </summary>
public sealed partial class MissingFieldsRule : IListingRule
{
    public string Code => "missing_field";

    public int Version => 2;

    public string Vertical => Re.Vertical;

    /// <summary>Types that sit on a floor of a building (the web app shows Floor for the same ones: listingFacts.ts).</summary>
    public static readonly IReadOnlySet<string> OnAFloor =
        new HashSet<string>(["apartment", "duplex", "triplex", "penthouse", "studio", "loft", "office", "shop", "showroom", "restaurant"]);

    /// <summary>Shared floor eligibility for deterministic missing-field checks and AI missing details.</summary>
    internal static bool ShouldCheckMissingFloor(Listing listing, string? type)
    {
        // The source's generic Commercial category takes precedence over a subtype inferred from text.
        if (IsCommercialCategory(listing) || type is "commercial" or "shop" or "land" or "showroom" or "restaurant"
            || CommercialDuplex().IsMatch(listing.Title ?? "") || IsMultiUnitOffering(listing))
        {
            return false;
        }

        if (IsPenthouse(listing, type))
        {
            return FloorForListing(listing) is not null;
        }

        // For a regular duplex the agency may still want the entry floor. But a layout described across
        // several floors cannot be reliably reduced to a single number; require explicit building-floor evidence.
        if (IsMultiLevelUnit(listing, type))
        {
            var text = $"{listing.Title}\n{listing.Description}";
            if (FloorNumber().IsMatch(text) || GroundFloor().IsMatch(text) || MultipleFloors().IsMatch(text) || MultiLevelSpan().IsMatch(text))
            {
                return FloorForListing(listing) is not null;
            }
        }

        return type is not null && OnAFloor.Contains(type);
    }

    internal static bool IsCommercialCategory(Listing listing) =>
        string.Equals(listing.Category?.Trim(), "commercial", StringComparison.OrdinalIgnoreCase);

    internal static bool IsCommercialDuplex(Listing listing) =>
        CommercialDuplex().IsMatch(listing.Title ?? "");

    private static bool IsPenthouse(Listing listing, string? type) =>
        type == "penthouse" || ((type is "apartment" or "duplex" or "triplex")
            && (PenthouseKind().IsMatch(listing.Category ?? "") || PenthouseKind().IsMatch(listing.Title ?? "")));

    [GeneratedRegex(@"\bpenthouse\b", RegexOptions.IgnoreCase)]
    private static partial Regex PenthouseKind();

    [GeneratedRegex(@"\b(?:two|three|2|3)\s+(?:separate\s+)?(?:floors|levels)\b", RegexOptions.IgnoreCase)]
    private static partial Regex MultiLevelSpan();

    private static bool IsMultiLevelUnit(Listing listing, string? type) =>
        type is "penthouse" or "duplex" or "triplex"
        || (type == "apartment" && (MultiLevelKind().IsMatch(listing.Category ?? "") || MultiLevelKind().IsMatch(listing.Title ?? "")
            || MultiLevelKind().IsMatch(listing.Description is { Length: > 300 } description ? description[..300] : listing.Description ?? "")));

    /// <summary>
    /// A development offered as several units rather than one advertised unit. Don't confuse "one apartment per
    /// floor" or a single apartment in a project with an actual multi-unit offering.
    /// </summary>
    internal static bool IsMultiUnitOffering(Listing listing)
    {
        var text = $"{listing.Title}\n{listing.Description}";
        return ChooseFloor().IsMatch(text) || SeparateUnits().IsMatch(text)
            || (ProjectOffer().IsMatch(text) && PluralUnits().IsMatch(text)
                && (StartingOffer().IsMatch(text) || EachUnit().IsMatch(text) || OffersUnits().IsMatch(text)));
    }

    [GeneratedRegex(@"\b(?:duplex|triplex)\s+(?:office|shop|showroom|warehouse)\b", RegexOptions.IgnoreCase)]
    private static partial Regex CommercialDuplex();

    [GeneratedRegex(@"\b(?:penthouse|duplex|triplex)\b", RegexOptions.IgnoreCase)]
    private static partial Regex MultiLevelKind();

    [GeneratedRegex(@"\b(?:pick|choose|select)\b[^.!?\r\n]{0,100}\bfloor\b", RegexOptions.IgnoreCase)]
    private static partial Regex ChooseFloor();

    [GeneratedRegex(@"\b(?:two|three|multiple|several|[2-9])\s+(?:adjacent|separate)\s+(?:apartments|units)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SeparateUnits();

    [GeneratedRegex(@"\b(?:project|development|under[\s-]+construction)\b|مشروع", RegexOptions.IgnoreCase)]
    private static partial Regex ProjectOffer();

    [GeneratedRegex(@"\b(?:apartments|units|residences)\b|شقق|وحدات", RegexOptions.IgnoreCase)]
    private static partial Regex PluralUnits();

    [GeneratedRegex(@"\bstarting(?:\s+price|\s+from|\s*\$)|\bprice\s+per\s+(?:square\s+metre|square\s+meter|sqm)|ابتداء", RegexOptions.IgnoreCase)]
    private static partial Regex StartingOffer();

    [GeneratedRegex(@"\beach\s+(?:apartment|unit)\b", RegexOptions.IgnoreCase)]
    private static partial Regex EachUnit();

    [GeneratedRegex(@"\b(?:offering|offers|available)\s+(?:\d+\s*(?:sqm|m2|m²)\s+)?(?:apartments|units)\b", RegexOptions.IgnoreCase)]
    private static partial Regex OffersUnits();

    public IEnumerable<FindingDraft> Check(Listing l, CheckContext context)
    {
        // Only fields this listing's own source supports.
        return Drafts().Where(d => context.Carries(l, d.Field!));

        IEnumerable<FindingDraft> Drafts()
        {
            var type = Re.PropertyType(l);
            if (l.PriceAmount is null)
            {
                yield return Missing("price_amount");
            }

            if (type == "land" ? Re.Int(l, "land_sqm") is null && Re.Int(l, "size_sqm") is null : Re.Int(l, "size_sqm") is null)
            {
                var field = type == "land" && context.Carries(l, "attributes.land_sqm") ? "attributes.land_sqm" : "attributes.size_sqm";
                var stated = type == "land" || IsMultiUnitOffering(l) ? null : SizeIn(l);
                yield return FromText(field, stated, "description");
            }

            if (Re.IsResidential(type) && !IsCommercialCategory(l) && !IsCommercialDuplex(l) && Re.Int(l, "bedrooms") is null)
            {
                yield return Missing("attributes.bedrooms");
            }

            if (l.Photos.Count == 0)
            {
                yield return Missing("photos");
            }

            if (type is not null && OnAFloor.Contains(type) && Re.Int(l, "floor") is null
                && ShouldCheckMissingFloor(l, type))
            {
                var stated = FloorForListing(l);
                var descriptionFloor = FloorIn(l.Description, IsMultiLevelUnit(l, type));
                yield return FromText("attributes.floor", stated, stated == descriptionFloor ? "description" : "title");
            }
        }

        static FindingDraft Missing(string field) => new(FindingKind.Confirmed, FindingSeverity.Missing) { Field = field };

        static FindingDraft FromText(string field, string? stated, string source) => stated is null
            ? Missing(field)
            : new FindingDraft(FindingKind.Likely, FindingSeverity.Missing)
            {
                Field = field,
                SuggestedValue = stated,
                Params = new() { ["source"] = source },
            };
    }

    /// <summary>The building floor stated by the title and description, never an inferred internal duplex level.</summary>
    internal static string? FloorForListing(Listing listing) =>
        FloorIn($"{listing.Title}\n{listing.Description}", IsMultiLevelUnit(listing, Re.PropertyType(listing)));

    /// <summary>
    /// A single unambiguous floor. Filter unrelated mentions individually, not the whole sentence: "5th floor,
    /// two apartments per floor" still gives the unit's floor. For multi-level units require explicit positioning.
    /// </summary>
    internal static string? FloorIn(string? description, bool requirePosition = false)
    {
        if (string.IsNullOrWhiteSpace(description))
        {
            return null;
        }

        var floors = new HashSet<int>();
        foreach (var line in Lines().Split(TextParts.Digits(description)))
        {
            // "10th and 11th floors" or "7th floor and 8th floor" must not collapse into one of the two.
            // A plural span could also be parking floors, so only evaluate it in the unit's context.
            if (MultipleFloors().Matches(line).Any(m => IsUnitMention(line, m, requirePosition)))
            {
                return null;
            }

            foreach (Match m in FloorNumber().Matches(line))
            {
                if (!IsUnitMention(line, m, requirePosition))
                {
                    continue;
                }

                var value = m.Groups["n"].Success ? m.Groups["n"].Value : m.Groups["m"].Value;
                if (int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) && n is >= -5 and <= 100)
                {
                    floors.Add(n);
                }
                else if (Ordinals.TryGetValue(value.ToLowerInvariant(), out var word))
                {
                    floors.Add(word);
                }
            }

            foreach (Match ground in GroundFloor().Matches(line))
            {
                if (IsUnitMention(line, ground, requirePosition))
                {
                    floors.Add(0);
                }
            }
        }

        return floors.Count == 1 ? floors.Single().ToString(CultureInfo.InvariantCulture) : null;
    }

    private static bool IsUnitMention(string line, Match match, bool requirePosition)
    {
        var before = line[..match.Index];
        var after = line[(match.Index + match.Length)..];
        // A trailing floor count is not a unit number ("2 apartments per floor 3 bedrooms").
        if (PerFloorPrefix().IsMatch(before) || NonUnitSuffix().IsMatch(after))
        {
            return false;
        }

        // The nearest named subject, rather than any word anywhere in the paragraph, determines ownership.
        var subject = Subjects().Matches(before).LastOrDefault();
        if (subject is not null && subject.Groups["other"].Success)
        {
            return false;
        }

        return !requirePosition || Positioned().IsMatch(before) || UnitSuffix().IsMatch(after);
    }

    private static readonly Dictionary<string, int> Ordinals = new()
    {
        ["first"] = 1, ["second"] = 2, ["third"] = 3, ["fourth"] = 4, ["fifth"] = 5, ["sixth"] = 6, ["seventh"] = 7,
        ["eighth"] = 8, ["ninth"] = 9, ["tenth"] = 10,
        ["الأول"] = 1, ["الاول"] = 1, ["الثاني"] = 2, ["الثالث"] = 3, ["الرابع"] = 4, ["الخامس"] = 5, ["السادس"] = 6,
        ["السابع"] = 7, ["الثامن"] = 8, ["التاسع"] = 9, ["العاشر"] = 10,
    };

    private const string Ordinal = @"(?:\d{1,2}(?:st|nd|rd|th)|first|second|third|fourth|fifth|sixth|seventh|eighth|ninth|tenth)";

    [GeneratedRegex(@"\b(?<n>\d{1,2})(?:st|nd|rd|th)[\s-]+floors?\b|\b(?<m>first|second|third|fourth|fifth|sixth|seventh|eighth|ninth|tenth)[\s-]+floors?\b|\bfloor\s*(?:no\.?|number|#|:)?\s*(?<m>-?\d{1,2})\b(?!\s*(?:floors|apartments|units|bedrooms|bathrooms|parking|sqm|m²|m2)\b)|الطابق\s*(?<m>-?\d{1,2}|الأول|الاول|الثاني|الثالث|الرابع|الخامس|السادس|السابع|الثامن|التاسع|العاشر)(?![\p{L}\p{N}])", RegexOptions.IgnoreCase)]
    private static partial Regex FloorNumber();

    [GeneratedRegex(@"\b" + Ordinal + @"(?:[\s-]+floors?)?\s*(?:and|&|/|to|-)\s*" + Ordinal + @"[\s-]+floors?\b", RegexOptions.IgnoreCase)]
    private static partial Regex MultipleFloors();

    [GeneratedRegex(@"\bground[\s-]+floor\b|الطابق\s+(?:الأرضي|الارضي)", RegexOptions.IgnoreCase)]
    private static partial Regex GroundFloor();

    [GeneratedRegex(@"\b(?<other>parking|parkings|garage|storage|cave|basement)\b|(?<other>مواقف|موقف|مستودع|قبو)|\b(?:apartment|flat|unit|residence|studio|office|duplex|penthouse|triplex|property)\b|شقة|العقار|دوبلكس", RegexOptions.IgnoreCase)]
    private static partial Regex Subjects();

    [GeneratedRegex(@"\b(?:per|each|every)\s*$|كل\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex PerFloorPrefix();

    [GeneratedRegex(@"^\s*[-:]?\s*(?:parking|garage|storage|cave|مواقف|موقف|مستودع)\b", RegexOptions.IgnoreCase)]
    private static partial Regex NonUnitSuffix();

    [GeneratedRegex(@"\b(?:on|at|in)\s+(?:the\s+)?$|(?:في|على)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Positioned();

    [GeneratedRegex(@"^\s+(?:apartment|flat|unit|residence|duplex|triplex|penthouse)\b", RegexOptions.IgnoreCase)]
    private static partial Regex UnitSuffix();

    [GeneratedRegex(@"[\r\n;|•]+|,\s+|(?<=[.!?؟])\s+")]
    private static partial Regex Lines();

    /// <summary>Use a stated single unit total, not the sum of component areas or an advertised terrace/garden.</summary>
    private static string? SizeIn(Listing listing)
    {
        var text = Cross.Text(listing);
        var total = TotalSize().Matches(text).Select(m => m.Groups["n"].Value).Distinct().ToList();
        if (total.Count > 0)
        {
            return total.Count == 1 && ValidSize(total[0]) ? total[0] : null;
        }

        var amounts = SizeNumber().Matches(text).Select(m => m.Groups["n"].Value).Distinct().ToList();
        return amounts.Count == 1 && ValidSize(amounts[0]) && !OtherSize().IsMatch(text) ? amounts[0] : null;

        static bool ValidSize(string value) => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n)
            && n is > 0 and <= 1_000_000;
    }

    [GeneratedRegex(@"\btotal\s+(?:size|area|sqm|m2|m²)\s*[:=]?\s*(?<n>\d+)\s*" + Cross.AreaUnit, RegexOptions.IgnoreCase)]
    private static partial Regex TotalSize();

    [GeneratedRegex(@"(?<![\d.])(?<n>\d+)\s*" + Cross.AreaUnit + @"(?![\p{L}\p{N}])", RegexOptions.IgnoreCase)]
    private static partial Regex SizeNumber();

    [GeneratedRegex(@"\b(?:terrace|garden|basement|roof(?:top)?|balcon(?:y|ies)|yard|land|plot|storage)\b|حديقة|تراس|أرض|سطح|قبو|شرفة", RegexOptions.IgnoreCase)]
    private static partial Regex OtherSize();

}

/// <summary>
/// Titles that read as keyword lists, shout, repeat a word or carry the REF, unless most of the agency's titles do the
/// same: that is its house style (see <see cref="CheckOptions.HouseStyleShare"/>), not a mistake on one listing.
/// </summary>
public sealed partial class TitleFormatRule : IListingRule
{
    public string Code => "title_format";

    public int Version => 3;

    public string Vertical => Re.Vertical;

    public IEnumerable<FindingDraft> Check(Listing l, CheckContext context)
    {
        if (l.Title is not { } title)
        {
            yield break;
        }

        // A habit most of the agency's titles share (keyword lists, the REF in every title) is its house style: asking
        // to change it on every listing helps no one.
        var style = HouseStyle(context);
        var problems = Problems(title).Where(p => !style.Contains(p)).ToList();
        if (problems.Count == 0)
        {
            yield break;
        }

        // A title in both languages is not rewritten (the Arabic would be lost), and neither is one whose wording is
        // ambiguous ("Paint houses" with townhouses in the Arabic): a person looks, with nothing suggested.
        var bilingual = TextParts.Arabic().IsMatch(title) && TextParts.Latin().IsMatch(title);
        var suggestion = bilingual || TextAmbiguity.PaintHouse(l) ? null : SuggestFromTitle(l, title) ?? SuggestTitle(l);
        yield return new FindingDraft(suggestion is null ? FindingKind.Verify : FindingKind.Likely, FindingSeverity.Polish)
        {
            Field = "title",
            CurrentValue = title,
            SuggestedValue = suggestion,
            Params = new() { ["problems"] = string.Join(",", problems) },
            Evidence = Re.Evidence(("problems", problems)),
        };
    }

    /// <summary>
    /// A slash list that already holds a sale or rent headline ("GROUND FLOOR SHOP FOR RENT/HIGH CEILING/MTAYLEB")
    /// becomes a sentence with the same words: headline, "with" features, then the place. Nothing is added and nothing
    /// is dropped; a segment with a number, a REF or Arabic stops the rewrite (the fields speak then).
    /// </summary>
    internal static string? SuggestFromTitle(Listing l, string title)
    {
        var segments = title.Split('/', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
        segments.RemoveAll(x => Re.RefInText().IsMatch(x));
        if (segments.Count < 3 || segments.Any(x => x.Any(char.IsDigit) || TextParts.Arabic().IsMatch(x)) || !ForSale().IsMatch(segments[0]) && !ForRent().IsMatch(segments[0]))
        {
            return null;
        }

        // The last segment is the place only when it is one word or the listing's own location says it; otherwise it may be
        // another feature ("Panoramic view") and the fields speak instead.
        if (!OneWord().IsMatch(segments[^1]) && l.Location?.Contains(segments[^1], StringComparison.OrdinalIgnoreCase) != true)
        {
            return null;
        }

        var head = Floor().Replace(segments[0].ToLowerInvariant().Trim(), "$1-floor");
        var features = segments.Skip(1).Take(segments.Count - 2).Select(x => x.ToLowerInvariant().Trim('.', ' '))
            .Select(x => x.StartsWith("with ", StringComparison.Ordinal) ? x : $"with {x}");
        var place = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(segments[^1].ToLowerInvariant());
        return $"{char.ToUpperInvariant(head[0])}{head[1..]} {string.Join(" and ", features)} – {place}";
    }

    [GeneratedRegex(@"\b(ground|top|first|second|third)\s+floor\b(?=\s+(?!for\b|in\b|at\b))")]
    private static partial Regex Floor();

    [GeneratedRegex(@"^[\p{L}'’-]+$")]
    private static partial Regex OneWord();

    [GeneratedRegex(@"\bunder[\s-]+construction\b|\boff[\s-]+plan\b|قيد\s+الإنشاء|قيد\s+الانشاء|قيد\s+البناء|على\s+الخريطة", RegexOptions.IgnoreCase)]
    private static partial Regex UnderConstruction();

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CheckContext, HashSet<string>> Styles = [];

    /// <summary>Title problems at least <see cref="CheckOptions.HouseStyleShare"/> of the agency's titles have.</summary>
    internal static HashSet<string> HouseStyle(CheckContext context) => Styles.GetValue(context, c =>
    {
        var titles = c.Active.Select(l => l.Title).OfType<string>().ToList();
        if (titles.Count < c.Options.HouseStyleMinListings)
        {
            return [];
        }

        return titles.SelectMany(Problems).GroupBy(p => p)
            .Where(g => g.Count() >= c.Options.HouseStyleShare * titles.Count)
            .Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
    });

    internal static List<string> Problems(string title)
    {
        var problems = new List<string>();
        if (title.Count(c => c == '/') >= 3)
        {
            problems.Add("keyword_list");
        }

        var letters = title.Where(char.IsAsciiLetter).ToList();
        if (letters.Count >= 10 && letters.Count(char.IsAsciiLetterUpper) > letters.Count * 0.8)
        {
            problems.Add("all_caps");
        }

        // A word written twice in a row ("for for sale"); "apartment … one apartment per floor" or a second "with" is fine.
        var words = Words().Matches(title.ToLowerInvariant()).Select(m => m.Value).ToList();
        if (words.Zip(words.Skip(1)).Any(p => p.First == p.Second && p.First.Length > 1))
        {
            problems.Add("repeated_words");
        }

        if (Re.RefInText().IsMatch(title))
        {
            problems.Add("ref_in_title");
        }

        return problems;
    }

    /// <summary>
    /// Built from facts only (architecture §4.7): "3-bedroom apartment for sale in Achrafieh, 180 m²".
    /// Website listings often have no deal type or a site category outside the vertical's types; the
    /// title then uses the category as written, and "for sale"/"for rent" only when the listing's own
    /// title says one and not the other. Null when not even the kind of property is known.
    /// </summary>
    internal static string? SuggestTitle(Listing l)
    {
        var type = Re.PropertyType(l);
        var kind = type ?? (string.IsNullOrWhiteSpace(l.Category) ? null : l.Category.Trim().ToLowerInvariant());
        if (kind is null)
        {
            return null;
        }

        // The listing's own words first; a deal type nobody backs is not stated.
        var dealType = PriceMeaning.Deal(l.Title, l.Description) ?? l.DealType ?? TitleDealType(l.Title);
        var project = Re.IsProject(l);
        var bedrooms = project ? null : Re.Int(l, "bedrooms");
        var size = project ? null : Re.Int(l, "size_sqm") ?? Re.Int(l, "land_sqm");
        var head = bedrooms is > 0 && Re.IsResidential(type) ? $"{bedrooms}-bedroom {kind}" : kind;
        var text = $"{char.ToUpperInvariant(head[0])}{head[1..]}";
        // A qualification the listing states stays in the title (a buyer must know the flat is not built yet).
        if (UnderConstruction().IsMatch($"{l.Title}\n{l.Description}") || Re.Text(l, "condition") == "under_construction")
        {
            text = $"Under-construction {char.ToLowerInvariant(text[0])}{text[1..]}";
        }

        if (dealType is not null)
        {
            text += $" for {dealType}";
        }

        // A site's catch-all area ("Other in Batroun") names the region after "in".
        if (l.Location is { } location && OtherArea().Replace(location.Split(',')[0].Trim(), "") is { Length: > 0 } area)
        {
            text += $" in {area}";
        }

        return size is { } s ? $"{text}, {s.ToString(CultureInfo.InvariantCulture)} m²" : text;
    }

    private static string? TitleDealType(string? title) => title is null
        ? null
        : (ForSale().IsMatch(title), ForRent().IsMatch(title)) switch
        {
            (true, false) => "sale",
            (false, true) => "rent",
            _ => null,
        };

    [GeneratedRegex(@"[\p{L}]+")]
    private static partial Regex Words();

    [GeneratedRegex(@"^other\s+in\s+", RegexOptions.IgnoreCase)]
    private static partial Regex OtherArea();

    // Stricter than Re.SaysRent (whose "location" also matches "prime location"): a suggested title
    // states the deal only when the listing's own title says it in so many words.
    [GeneratedRegex(@"\bfor\s+sale\b|للبيع", RegexOptions.IgnoreCase)]
    private static partial Regex ForSale();

    [GeneratedRegex(@"\bfor\s+rent\b|للإيجار|للايجار", RegexOptions.IgnoreCase)]
    private static partial Regex ForRent();
}

/// <summary>The title's "REF #..." differs from the listing's REF.</summary>
public sealed class RefMismatchRule : IListingRule
{
    public string Code => "ref_mismatch";

    public int Version => 1;

    public string Vertical => Re.Vertical;

    public IEnumerable<FindingDraft> Check(Listing l, CheckContext context)
    {
        if (l.Ref is null || l.Title is null || Re.RefInText().Match(l.Title) is not { Success: true } match)
        {
            yield break;
        }

        var inTitle = match.Groups[1].Value.ToUpperInvariant();
        if (inTitle != l.Ref)
        {
            yield return new FindingDraft(FindingKind.Confirmed, FindingSeverity.Serious)
            {
                Field = "title",
                CurrentValue = l.Title,
                Params = new() { ["titleRef"] = inTitle, ["ref"] = l.Ref },
            };
        }
    }
}

/// <summary>The same REF on more than one active listing.</summary>
public sealed class DuplicateRefRule : IListingRule
{
    public string Code => "duplicate_ref";

    public int Version => 2;

    public string Vertical => Re.Vertical;

    public IEnumerable<FindingDraft> Check(Listing l, CheckContext context)
    {
        if (l.Ref is null || !context.ListingsByRef.TryGetValue(l.Ref, out var ids) || ids.Count < 2)
        {
            yield break;
        }

        // A shared REF (also one that is the same only after a wrapper such as "#" or "REF#" is removed) is a question for
        // a person, not proof that the listings are the same item: nothing is merged or changed.
        yield return new FindingDraft(FindingKind.Verify, FindingSeverity.Serious)
        {
            Field = "ref",
            CurrentValue = l.Ref,
            Params = new() { ["count"] = ids.Count.ToString(CultureInfo.InvariantCulture) },
            Evidence = Re.Evidence(("listings", ids.Where(id => id != l.Id).ToList())),
        };
    }
}

/// <summary>
/// A repeated image address may indicate a shared cover, but can also be a legitimate project photo.
/// Only a clearly named banner or logo suggests a replacement; a shared address alone asks a person to verify.
/// </summary>
public sealed partial class SharedCoverPhotoRule : IListingRule
{
    public string Code => "shared_cover_photo";

    public int Version => 4;

    public string Vertical => Re.Vertical;

    public IEnumerable<FindingDraft> Check(Listing l, CheckContext context)
    {
        // A development's rendering is legitimately shared by its units; a file name never proves a banner on its own.
        var photos = l.Photos.OrderBy(p => p.Position).ToList();
        if (photos.Count == 0 || CheckContext.CoverKey(l) is not { } key
            || CheckContext.PhotoName(photos[0].SourceUrl) is not { } name || Rendering().IsMatch(name))
        {
            yield break;
        }

        var shared = context.CoverPhotoUse.GetValueOrDefault(key);
        var banner = IsBanner(name);
        if (shared < context.Options.SharedCoverMinListings && !banner)
        {
            yield break;
        }

        // An identical photo is not proof of a banner. Do not propose a swap without banner evidence.
        var better = banner ? photos.Skip(1).FirstOrDefault(p => CheckContext.PhotoKey(p.SourceUrl) is { } k
            && context.CoverPhotoUse.GetValueOrDefault(k) < context.Options.SharedCoverMinListings
            && CheckContext.PhotoName(p.SourceUrl) is { } alternativeName && !IsBanner(alternativeName)) : null;
        var parameters = new Dictionary<string, string>
        {
            ["count"] = Math.Max(shared, 1).ToString(CultureInfo.InvariantCulture),
            ["reason"] = banner ? "banner" : "shared",
        };
        if (better is not null)
        {
            parameters["position"] = (photos.IndexOf(better) + 1).ToString(CultureInfo.InvariantCulture);
        }

        // Without banner evidence or a usable alternative, a person looks; nothing is suggested.
        yield return new FindingDraft(better is null ? FindingKind.Verify : FindingKind.Likely, FindingSeverity.Polish)
        {
            Field = "photos",
            CurrentValue = photos[0].SourceUrl,
            SuggestedValue = better?.SourceUrl,
            Params = parameters,
        };
    }

    [GeneratedRegex(@"render|rendering|3d|perspective|masterplan|master[\s_-]?plan", RegexOptions.IgnoreCase)]
    private static partial Regex Rendering();

    private static bool IsBanner(string key) => Banner().IsMatch(Uri.UnescapeDataString(key));

    // Words a portal banner, a logo or a "for sale" card carries in its file name. Image text itself needs the AI.
    [GeneratedRegex(@"(?:^|[\s_-])(?:olx|banner|logo|for[\s_-]?sale|for[\s_-]?rent|sold|placeholder|coming[\s_-]?soon)(?:$|[\s_-]|\d)", RegexOptions.IgnoreCase)]
    private static partial Regex Banner();
}

/// <summary>
/// Listed longer ago than the agency's setting (<see cref="CheckContext.OutdatedAfterMonths"/>, 6 months unless it
/// changes it; 0 turns this off) and still active: a person should confirm it's still available.
/// </summary>
public sealed class PossiblyOutdatedRule : IListingRule
{
    public string Code => "possibly_outdated";

    public int Version => 1;

    public string Vertical => Re.Vertical;

    private static readonly string[] Formats = ["dd/MM/yyyy", "d/M/yyyy", "yyyy-MM-dd", "dd-MM-yyyy", "dd.MM.yyyy"];

    public IEnumerable<FindingDraft> Check(Listing l, CheckContext context)
    {
        if (l.Status != ListingStatus.Active || context.OutdatedAfterMonths <= 0
            || Re.Text(l, "listed_on") is not { } listed
            || !DateTime.TryParseExact(listed, Formats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var date))
        {
            yield break;
        }

        var days = (int)(context.Now.UtcDateTime - date).TotalDays;
        if (date.AddMonths(context.OutdatedAfterMonths) < context.Now.UtcDateTime)
        {
            // Never a suggestion, never a status change: only "verify availability".
            yield return new FindingDraft(FindingKind.Verify, FindingSeverity.Serious)
            {
                Params = new() { ["days"] = days.ToString(CultureInfo.InvariantCulture), ["listedOn"] = listed },
            };
        }
    }
}

/// <summary>Registers the real-estate rules.</summary>
public static class RealEstateRules
{
    public static IReadOnlyList<IListingRule> All { get; } =
    [
        new DealTypePriceRule(), new PricePerSqmRule(), new InstalmentPriceRule(), new PriceOutlierRule(), new MissingFieldsRule(),
        new TitleFormatRule(), new RefMismatchRule(), new DuplicateRefRule(), new SharedCoverPhotoRule(), new PossiblyOutdatedRule(),
        new NearDuplicateRule(Re.Vertical),
        new KnownTypoRule(), new DetailsContradictRule(), new VagueLocationRule(),
        new StartingPriceRule(), new LanguageMismatchRule(), new TextWordingRule(), new FactConflictRule(),
        new AreaVsTextRule(), new CountsVsTextRule(), new LocationVsTitleRule(), new TypeVsTitleRule(), new PriceVsTextRule(), new DetailsOnlyInTextRule(),
    ];
}
