using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using BaytReel.Core.Checks;
using BaytReel.Core.Listings;
using BaytReel.Core.Verticals;

namespace BaytReel.Fix.AiReview;

/// <summary>An AI review issue that passed the checks below, ready to become a finding.</summary>
public sealed record AiFindingDraft(string Code, FindingSeverity Severity, string Field, string? CurrentValue, string SuggestedValue, string Quote);

/// <summary>
/// Code checks on the AI's answer (architecture §4.7, "validation after the model"): an issue survives only when
/// its quote is really in the listing's text, its field exists, its value is one the vertical accepts (and a number
/// in it appears in the quote), and it says something new. Everything else is dropped, never shown.
/// </summary>
public static partial class ListingReviewRules
{
    public const string Mismatch = "ai_mismatch";
    public const string MissingDetail = "ai_missing_detail";
    public const string Typo = "ai_typo";

    public static List<AiFindingDraft> Check(Listing listing, ListingReviewAnswer answer, VerticalDefinition vertical, IReadOnlySet<string> fieldsAlreadyReported)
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
            var draft = issue.Type switch
            {
                "mismatch" when current is not null => Value(issue.Field, suggested, quote, vertical) is { } value && !Same(value, current)
                    && !SameKind(issue.Field, value, current, vertical)
                    ? new AiFindingDraft(Mismatch, FindingSeverity.Serious, issue.Field, current, value, quote)
                    : null,
                "missing_detail" when current is null => Value(issue.Field, suggested, quote, vertical) is { } value
                    ? new AiFindingDraft(MissingDetail, FindingSeverity.Missing, issue.Field, null, value, quote)
                    : null,
                "typo" when issue.Field == "title" && current is not null && IsSmallCorrection(current, suggested)
                    => new AiFindingDraft(Typo, FindingSeverity.Polish, "title", current, suggested, quote),
                _ => null,
            };
            if (draft is not null)
            {
                drafts.Add(draft);
            }
        }

        return drafts;
    }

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
    private static bool SameKind(string field, string suggested, string current, VerticalDefinition vertical) =>
        vertical.KindAttribute is { } kind
        && (field == "category" || field == "attributes." + kind)
        && vertical.Consistent(kind, suggested, current);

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
