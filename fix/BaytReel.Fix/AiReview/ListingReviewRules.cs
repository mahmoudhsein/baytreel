using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using BaytReel.Core.Checks;
using BaytReel.Core.Listings;
using BaytReel.Core.Verticals;
using BaytReel.Core.Verticals.RealEstate;
using BaytReel.Core.Verticals.RealEstate.Rules;

namespace BaytReel.Fix.AiReview;

/// <summary>An AI review issue that passed the checks below, ready to become a finding.</summary>
/// <remarks>A <see cref="FindingKind.Verify"/> draft has no suggested value: a person checks it.</remarks>
public sealed record AiFindingDraft(string Code, FindingSeverity Severity, string Field, string? CurrentValue, string? SuggestedValue, string Quote,
    FindingKind Kind = FindingKind.Likely);

/// <summary>
/// Code checks on the AI's answer (architecture §4.7, "validation after the model"): an issue survives only when
/// its quote is really in the listing's text, its field exists, its value is one the vertical accepts (and a number
/// in it appears in the quote), and it says something new. Everything else is dropped, never shown.
/// </summary>
public static partial class ListingReviewRules
{
    public const string Mismatch = "ai_mismatch";
    private const decimal Tolerance = 0.02m;
    public const string MissingDetail = MissingInformation.AiCheckCode;
    public const string Typo = "ai_typo";

    /// <summary>The text gives the rent for another period without saying which: ask for the period, never change the price.</summary>
    public const string RentPeriod = "ai_rent_period";

    /// <param name="fieldsInUse">Fields the listing source actually supports; missing details not in this set are dropped. Null: no source filter.</param>
    public static List<AiFindingDraft> Check(Listing listing, ListingReviewAnswer answer, VerticalDefinition vertical, IReadOnlySet<string> fieldsAlreadyReported,
        IReadOnlySet<string>? fieldsInUse = null)
    {
        var text = Normalize($"{listing.Title}\n{listing.Description}");
        var fields = ListingReviewTask.Fields(vertical).ToHashSet(StringComparer.Ordinal);
        var drafts = new List<AiFindingDraft>();
        foreach (var issue in answer.Issues ?? [])
        {
            var quote = issue.Quote?.Trim() ?? "";
            var suggested = issue.SuggestedValue?.Trim();
            if (!fields.Contains(issue.Field) || fieldsAlreadyReported.Contains(issue.Field) || drafts.Any(d => d.Field == issue.Field)
                || quote.Length is < 2 or > 300 || !text.Contains(Normalize(quote), StringComparison.Ordinal)
                || string.IsNullOrEmpty(suggested))
            {
                continue;
            }

            var current = CurrentValue(listing, issue.Field);

            // A quote such as "3 bedrooms" does not prove a total if a master is listed separately.
            // Reject ambiguous bedroom suggestions before they can become a likely fix.
            if (issue.Field == "attributes.bedrooms" && (issue.Type is "mismatch" or "missing_detail")
                && (BedroomCount.MentionsMaster(listing.Title) || BedroomCount.MentionsMaster(listing.Description)))
            {
                var title = BedroomCount.Read(listing.Title);
                var description = BedroomCount.Read(listing.Description);
                if ((BedroomCount.MentionsMaster(listing.Title) && title is null)
                    || (BedroomCount.MentionsMaster(listing.Description) && description is null)
                    || (title is not null && description is not null && title.Total != description.Total)
                    || (description ?? title) is not { } total
                    || !int.TryParse(suggested, NumberStyles.None, CultureInfo.InvariantCulture, out var proposed)
                    || proposed != total.Total)
                {
                    continue;
                }
            }

            // A rent given for another period (2,500 a month vs "30,000$" a year) is the same rent. The price stays;
            // when neither the listing nor the quote says which period, a person is asked to state it.
            if (issue.Type == "mismatch" && issue.Field == "price_amount" && current is not null
                && Value(issue.Field, suggested, quote, vertical) is { } price && OtherPeriod(listing, price, current, quote))
            {
                if ((listing.PricePeriod is null || !(Yearly().IsMatch(quote) || Monthly().IsMatch(quote))) && drafts.All(d => d.Code != RentPeriod))
                {
                    drafts.Add(new AiFindingDraft(RentPeriod, FindingSeverity.Missing, "price_period",
                        listing.PricePeriod?.ToString().ToLowerInvariant(), null, quote, FindingKind.Verify));
                }

                continue;
            }
            var draft = issue.Type switch
            {
                "mismatch" when current is not null => Value(issue.Field, suggested, quote, vertical) is { } value && !Same(value, current)
                    && !SameKind(issue.Field, value, current, vertical, listing) && !Negligible(issue.Field, value, current)
                    && !SpellingVariant(issue.Field, value, current)
                    ? MismatchDraft(issue.Field, current, value, quote, text)
                    : null,
                "missing_detail" when MissingInformation.CanReport(listing, issue.Field, vertical, fieldsInUse) => Value(issue.Field, suggested, quote, vertical) is { } value
                    ? new AiFindingDraft(MissingDetail, FindingSeverity.Missing, issue.Field, null, value, quote)
                    : null,
                "typo" when issue.Field == "title" && current is not null && IsSmallCorrection(current, suggested)
                    => new AiFindingDraft(Typo, FindingSeverity.Polish, "title", current, suggested, quote),
                _ => null,
            };
            if (draft is not null)
            {
                // Read the vertical's evidence before accepting missing details and payment-term discrepancies.
                // It can reject a misleading quote or normalize the proposal to the agency's payment classification.
                if (draft.Code == MissingDetail || (draft.Code == Mismatch && draft.Field == "attributes.payment_terms"))
                {
                    var reviewed = vertical.Review(listing, draft.Code, new FindingDraft(draft.Kind, draft.Severity)
                    {
                        Field = draft.Field,
                        CurrentValue = draft.CurrentValue,
                        SuggestedValue = draft.SuggestedValue,
                        Params = new() { ["quote"] = draft.Quote },
                    });
                    if (reviewed is null)
                    {
                        continue;
                    }

                    draft = draft with { Kind = reviewed.Kind, CurrentValue = reviewed.CurrentValue ?? draft.CurrentValue, SuggestedValue = reviewed.SuggestedValue };
                }

                drafts.Add(draft);
            }
        }

        return drafts;
    }

    /// <summary>
    /// A size or price that differs by less than <see cref="Tolerance"/> is rounding (6,461 against 6,462 m²), not a mismatch.
    /// </summary>
    private static bool Negligible(string field, string suggested, string current) =>
        field is "price_amount" or "attributes.size_sqm" or "attributes.land_sqm"
        && decimal.TryParse(suggested, NumberStyles.Number, CultureInfo.InvariantCulture, out var a)
        && decimal.TryParse(current, NumberStyles.Number, CultureInfo.InvariantCulture, out var b)
        && a > 0 && b > 0 && Math.Abs(a - b) / Math.Max(a, b) <= Tolerance;

    /// <summary>A location the text spells another way ("Broummana" for "Broumana") is the same place: the site uses both.</summary>
    private static bool SpellingVariant(string field, string suggested, string current)
    {
        if (field != "location")
        {
            return false;
        }

        var (a, b) = (Letters(suggested), Letters(current));
        return a.Length > 0 && b.Length > 0 && (a.Contains(b, StringComparison.Ordinal) || b.Contains(a, StringComparison.Ordinal) || Edits(a, b) <= 2);

        static string Letters(string value) => new(value.ToLowerInvariant().Where(char.IsLetter).ToArray());
    }

    private static int Edits(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var diagonal = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var above = row[j];
                row[j] = Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1), diagonal + (a[i - 1] == b[j - 1] ? 0 : 1));
                diagonal = above;
            }
        }

        return row[b.Length];
    }

    /// <summary>
    /// A mismatch is a fix when the text proves the value. A size is not: when the text also names a terrace, garden,
    /// basement or a total, the field may be right and the text another measure, so the person is asked to check and no
    /// number is suggested.
    /// </summary>
    private static AiFindingDraft MismatchDraft(string field, string current, string value, string quote, string text) =>
        field is "attributes.size_sqm" or "attributes.land_sqm" && OtherAreas().IsMatch(text)
            ? new AiFindingDraft(Mismatch, FindingSeverity.Serious, field, current, null, quote, FindingKind.Verify)
            : new AiFindingDraft(Mismatch, FindingSeverity.Serious, field, current, value, quote);

    // Words that mean the text may be measuring something other than the field (text is data; fixed list).
    [GeneratedRegex(@"\b(?:terrace|garden|basement|roof(?:top)?|balcon(?:y|ies)|yard|total|overall|storage)\b|حديقة|تراس|سطح|قبو|بدروم|شرفة|إجمالي|اجمالي", RegexOptions.IgnoreCase)]
    private static partial Regex OtherAreas();

    /// <summary>The listing's value for a field as findings show it; null when empty.</summary>
    public static string? CurrentValue(Listing listing, string field) => field switch
    {
        "title" => listing.Title,
        "deal_type" => listing.DealType,
        "category" => listing.Category,
        "price_amount" => listing.PriceAmount?.ToString(CultureInfo.InvariantCulture),
        "location" => listing.Location,
        _ when field.StartsWith("attributes.", StringComparison.Ordinal)
               && listing.Attributes.TryGetValue(field["attributes.".Length..], out var value) =>
            value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText(),
        _ => null,
    };

    /// <summary>The suggested value as the vertical would store it, or null when it isn't acceptable.</summary>
    private static string? Value(string field, string suggested, string quote, VerticalDefinition vertical)
    {
        switch (field)
        {
            case "deal_type":
                var deal = suggested.ToLowerInvariant();
                return vertical.DealTypes.Contains(deal) ? deal : null;
            case "price_amount":
                return long.TryParse(suggested.Replace(",", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal),
                           NumberStyles.None, CultureInfo.InvariantCulture, out var price) && price > 0 && NumberIn(price.ToString(CultureInfo.InvariantCulture), quote)
                    ? price.ToString(CultureInfo.InvariantCulture)
                    : null;
            case "category":
                return suggested.Length <= 80 ? suggested : null;
            case "location":
                return suggested.Length <= 200 ? suggested : null;
            case "title":
                return null;
        }

        var name = field["attributes.".Length..];
        var (valid, _) = vertical.Validate(new Dictionary<string, JsonElement> { [name] = JsonSerializer.SerializeToElement(suggested) });
        if (!valid.TryGetValue(name, out var value))
        {
            return null;
        }

        // A number is a fact: it must be written in the quote, not worked out or guessed.
        if (value.ValueKind == JsonValueKind.Number && !NumberIn(value.GetRawText(), quote))
        {
            return null;
        }

        return value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText();
    }

    private static bool Same(string suggested, string current) =>
        string.Equals(Normalize(suggested), Normalize(current), StringComparison.Ordinal)
        || (decimal.TryParse(suggested, NumberStyles.Number, CultureInfo.InvariantCulture, out var a)
            && decimal.TryParse(current, NumberStyles.Number, CultureInfo.InvariantCulture, out var b) && a == b);

    /// <summary>
    /// A more specific kind isn't a contradiction: a listing typed "apartment" whose text says "duplex" is right as
    /// it is (the vertical decides which values are consistent). Applies to the kind attribute and the category.
    /// </summary>
    private static bool SameKind(string field, string suggested, string current, VerticalDefinition vertical, Listing listing) =>
        vertical.KindAttribute is { } kind
        && (field == "category" || field == "attributes." + kind)
        && (vertical is RealEstateVertical realEstate
            ? realEstate.ConsistentWithText(current, suggested, $"{listing.Title}\n{listing.Description}")
            : vertical.Consistent(kind, suggested, current));

    /// <summary>
    /// A rent's price for another period isn't a contradiction: 2,500 a month and "30,000$" a year are the same rent.
    /// True when one is twelve times the other, or when the quote names a period (yearly, annual, per year, سنوي, or
    /// monthly, شهري) other than the listing's.
    /// </summary>
    private static bool OtherPeriod(Listing listing, string suggested, string current, string quote)
    {
        if (!decimal.TryParse(suggested, NumberStyles.Number, CultureInfo.InvariantCulture, out var a)
            || !decimal.TryParse(current, NumberStyles.Number, CultureInfo.InvariantCulture, out var b) || a <= 0 || b <= 0)
        {
            return false;
        }

        var period = listing.PricePeriod ?? (listing.DealType == "rent" ? PricePeriod.Monthly : PricePeriod.Total);
        var ratio = a > b ? a / b : b / a;
        if (period != PricePeriod.Total && Math.Abs(ratio - 12) <= 0.25m)
        {
            return true;
        }

        return (Yearly().IsMatch(quote) && period != PricePeriod.Yearly) || (Monthly().IsMatch(quote) && period != PricePeriod.Monthly);
    }

    // Period words as agencies write them in English, Arabic and the French common in Lebanese listings (text is data only).
    [GeneratedRegex(@"\b(?:yearly|annual(?:ly)?|per\s+year|a\s+year|per\s+annum|par\s+an|annuel(?:le)?)\b|سنوي|سنويا|سنوياً|بالسنة|في\s*السنة", RegexOptions.IgnoreCase)]
    private static partial Regex Yearly();

    [GeneratedRegex(@"\b(?:monthly|per\s+month|a\s+month|par\s+mois|mensuel(?:le)?)\b|شهري|شهريا|شهرياً|بالشهر|في\s*الشهر", RegexOptions.IgnoreCase)]
    private static partial Regex Monthly();

    /// <summary>"250" in "250 m²", "250,000" or "٢٥٠" (Arabic-Indic digits count too).</summary>
    private static bool NumberIn(string number, string quote)
    {
        var digits = new string(quote.Select(c => char.IsDigit(c) ? (char)('0' + (int)char.GetNumericValue(c)) : c).ToArray())
            .Replace(",", "", StringComparison.Ordinal);
        return Regex.IsMatch(digits, $@"(?<![\d.]){Regex.Escape(number)}(?![\d])", RegexOptions.None, TimeSpan.FromSeconds(1));
    }

    /// <summary>A spelling fix, not a rewrite: a few letters change.</summary>
    private static bool IsSmallCorrection(string current, string suggested)
    {
        if (suggested.Length > ListingStore.TitleMaxLength || current == suggested)
        {
            return false;
        }

        var distance = Distance(current, suggested);
        return distance > 0 && distance <= Math.Max(2, current.Length / 10);
    }

    private static int Distance(string a, string b)
    {
        if (Math.Abs(a.Length - b.Length) > 40)
        {
            return int.MaxValue;
        }

        var previous = Enumerable.Range(0, b.Length + 1).ToArray();
        var row = new int[b.Length + 1];
        for (var i = 1; i <= a.Length; i++)
        {
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                row[j] = Math.Min(Math.Min(row[j - 1] + 1, previous[j] + 1), previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            }

            (previous, row) = (row, previous);
        }

        return previous[b.Length];
    }

    private static string Normalize(string text) => Whitespace().Replace(text, " ").Trim().ToLowerInvariant();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
