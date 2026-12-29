using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;

namespace BaytReel.Core.Verticals;

public enum AttributeKind
{
    Integer,
    Decimal,
    Text,

    /// <summary>One of <see cref="AttributeDefinition.AllowedValues"/> (lowercase snake_case).</summary>
    Choice,
    Boolean,
}

/// <summary>One field of a vertical's <c>attributes</c> bag.</summary>
public sealed record AttributeDefinition(string Name, AttributeKind Kind)
{
    public decimal? Min { get; init; }

    public decimal? Max { get; init; }

    public int MaxLength { get; init; } = 200;

    public IReadOnlyList<string> AllowedValues { get; init; } = [];

    /// <summary>Display unit, e.g. "m²".</summary>
    public string? Unit { get; init; }
}

/// <summary>A value the vertical rejected; listed on the source's page, never silently dropped.</summary>
public sealed record AttributeProblem(string Name, string Code, string? Value);

/// <summary>
/// What a kind of catalog item looks like (architecture §4.4). The core stores listings with an
/// <c>attributes</c> bag; the vertical says which attributes exist and what values are valid. A new
/// vertical (cars, ...) adds a definition, not a core migration.
/// </summary>
public abstract class VerticalDefinition
{
    private FrozenDictionary<string, AttributeDefinition>? _byName;

    /// <summary>Stored in <c>listings.vertical</c>: "real_estate".</summary>
    public abstract string Id { get; }

    public abstract IReadOnlyList<AttributeDefinition> Attributes { get; }

    /// <summary>Deal types this vertical uses ("sale", "rent").</summary>
    public abstract IReadOnlyList<string> DealTypes { get; }

    /// <summary>
    /// The shared evidence step: every check's proposal passes through it before it is stored. A vertical reads
    /// everything known about the listing (title, description, fields) and returns the draft unchanged when nothing
    /// there explains the current value or contradicts the proposal, <c>null</c> when something does explain it (no
    /// finding), or a <see cref="Checks.FindingKind.Verify"/> draft without a suggestion and with
    /// <c>Params["reason"]</c> when the evidence is mixed or missing. By default every draft stands.
    /// </summary>
    public virtual Checks.FindingDraft? Review(Listings.Listing listing, string ruleCode, Checks.FindingDraft draft) => draft;

    /// <summary>Whether an empty field applies to this kind of listing.</summary>
    public virtual bool IsApplicableMissingField(Listings.Listing listing, string field) => true;

    /// <summary>The integer attribute prices are compared per unit of ("size_sqm"), if the vertical has one.</summary>
    public virtual string? SizeAttribute => null;

    /// <summary>
    /// Attributes two listings of the same item can't disagree on ("bedrooms", "floor"): near-duplicate
    /// detection only pairs listings whose known values here are equal.
    /// </summary>
    public virtual IReadOnlyList<string> DuplicateMatchAttributes => [];

    /// <summary>The choice attribute that says what kind of item it is ("property_type"); the free-text category maps onto it.</summary>
    public virtual string? KindAttribute => null;

    /// <summary>
    /// Whether two values of an attribute describe the same thing, so neither contradicts the other. By default
    /// only equal values do; a vertical can treat a value and its subtypes as consistent (an apartment and a duplex).
    /// </summary>
    public virtual bool Consistent(string attribute, string a, string b) =>
        string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    public AttributeDefinition? Find(string name) =>
        (_byName ??= Attributes.ToFrozenDictionary(a => a.Name)).GetValueOrDefault(name);

    /// <summary>
    /// Keeps the values the schema accepts, normalized (numbers as numbers, choices lowercase), and
    /// reports the rest. Unknown attribute names are reported too.
    /// </summary>
    public (Dictionary<string, JsonElement> Valid, List<AttributeProblem> Problems) Validate(IReadOnlyDictionary<string, JsonElement> input)
    {
        var valid = new Dictionary<string, JsonElement>();
        var problems = new List<AttributeProblem>();
        foreach (var (name, value) in input)
        {
            if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                continue;
            }

            var definition = Find(name);
            if (definition is null)
            {
                problems.Add(new AttributeProblem(name, "unknown_attribute", Short(value)));
                continue;
            }

            if (Normalize(definition, value) is { } normalized)
            {
                valid[name] = normalized;
            }
            else
            {
                problems.Add(new AttributeProblem(name, "invalid_value", Short(value)));
            }
        }

        return (valid, problems);
    }

    private static JsonElement? Normalize(AttributeDefinition definition, JsonElement value)
    {
        var text = value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : value.GetRawText();
        switch (definition.Kind)
        {
            case AttributeKind.Integer:
            case AttributeKind.Decimal:
                if (!decimal.TryParse(text.Replace(",", "", StringComparison.Ordinal), NumberStyles.Number, CultureInfo.InvariantCulture, out var number)
                    || (definition.Kind == AttributeKind.Integer && number != decimal.Truncate(number))
                    || number < definition.Min || number > definition.Max)
                {
                    return null;
                }

                return definition.Kind == AttributeKind.Integer
                    ? JsonSerializer.SerializeToElement((long)number)
                    : JsonSerializer.SerializeToElement(number);
            case AttributeKind.Boolean:
                return text.ToLowerInvariant() switch
                {
                    "true" or "yes" or "1" => JsonSerializer.SerializeToElement(true),
                    "false" or "no" or "0" => JsonSerializer.SerializeToElement(false),
                    _ => null,
                };
            case AttributeKind.Choice:
                var choice = text.ToLowerInvariant().Replace(' ', '_').Replace('-', '_');
                return definition.AllowedValues.Contains(choice) ? JsonSerializer.SerializeToElement(choice) : null;
            default:
                return text.Length is > 0 and var length && length <= definition.MaxLength
                    ? JsonSerializer.SerializeToElement(text)
                    : null;
        }
    }

    private static string Short(JsonElement value)
    {
        var text = value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText();
        return text.Length <= 80 ? text : text[..80];
    }
}

/// <summary>The verticals registered in code, by id.</summary>
public sealed class VerticalRegistry(IEnumerable<VerticalDefinition> verticals)
{
    private readonly FrozenDictionary<string, VerticalDefinition> _byId = verticals.ToFrozenDictionary(v => v.Id);

    public VerticalDefinition Get(string id) => _byId.GetValueOrDefault(id)
        ?? throw new InvalidOperationException($"Unknown vertical '{id}'.");

    public bool Exists(string id) => _byId.ContainsKey(id);
}
