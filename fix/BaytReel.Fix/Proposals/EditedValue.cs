using System.Globalization;
using System.Text.Json;
using BaytReel.Core.Common;
using BaytReel.Core.Verticals;

namespace BaytReel.Fix.Proposals;

/// <summary>
/// A value a reviewer typed for a field, checked and written the way the listing stores it, so an
/// export never carries "sael" as a deal type or "45o,000" as a price. Structured fields follow the
/// vertical (deal types, attribute schema); free text only has to fit.
/// </summary>
public static class EditedValue
{
    public const long MaxPrice = 1_000_000_000;

    /// <summary>The value to store, or the validation code that explains why it can't be.</summary>
    public static (string? Value, string? Error) Normalize(string field, string value, VerticalDefinition vertical)
    {
        value = value.Trim();
        switch (field)
        {
            case "deal_type":
                var deal = value.ToLowerInvariant();
                return vertical.DealTypes.Contains(deal) ? (deal, null) : (null, ValidationCodes.Unsupported);
            case "price_amount":
                var digits = value.Replace("$", "", StringComparison.Ordinal).Replace("USD", "", StringComparison.OrdinalIgnoreCase)
                    .Replace(",", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal);
                if (!long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var price))
                {
                    return (null, ValidationCodes.Unsupported);
                }

                return price is > 0 and <= MaxPrice ? (price.ToString(CultureInfo.InvariantCulture), null) : (null, ValidationCodes.OutOfRange);
        }

        if (!field.StartsWith("attributes.", StringComparison.Ordinal))
        {
            return (value, null);
        }

        var name = field["attributes.".Length..];
        var definition = vertical.Find(name);
        if (definition is null)
        {
            return (value, null);
        }

        var (valid, _) = vertical.Validate(new Dictionary<string, JsonElement> { [name] = JsonSerializer.SerializeToElement(value) });
        if (valid.TryGetValue(name, out var normalized))
        {
            return (normalized.ValueKind == JsonValueKind.String ? normalized.GetString() : normalized.GetRawText(), null);
        }

        return definition.Kind switch
        {
            AttributeKind.Integer or AttributeKind.Decimal => (null, decimal.TryParse(value.Replace(",", "", StringComparison.Ordinal),
                NumberStyles.Number, CultureInfo.InvariantCulture, out _) ? ValidationCodes.OutOfRange : ValidationCodes.Unsupported),
            AttributeKind.Text => (null, ValidationCodes.TooLong),
            _ => (null, ValidationCodes.Unsupported),
        };
    }
}
