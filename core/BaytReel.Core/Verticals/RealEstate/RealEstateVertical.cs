namespace BaytReel.Core.Verticals.RealEstate;

/// <summary>
/// Lebanese residential and commercial real estate. Real-estate specifics live here, not in core
/// types; per-agency differences (REF pattern, price thresholds) are agency configuration.
/// </summary>
public sealed class RealEstateVertical : VerticalDefinition
{
    public const string VerticalId = "real_estate";

    public static readonly IReadOnlyList<string> PropertyTypes =
    [
        "apartment", "duplex", "triplex", "penthouse", "studio", "chalet", "villa", "house", "townhouse",
        "land", "building", "office", "shop", "showroom", "warehouse", "factory", "restaurant", "hotel",
        "farm", "other",
    ];

    public override string Id => VerticalId;

    public override IReadOnlyList<string> DealTypes { get; } = ["sale", "rent"];

    public override string? SizeAttribute => "size_sqm";

    public override IReadOnlyList<string> DuplicateMatchAttributes { get; } = ["property_type", "bedrooms", "bathrooms", "floor"];

    public override IReadOnlyList<AttributeDefinition> Attributes { get; } =
    [
        new("property_type", AttributeKind.Choice) { AllowedValues = PropertyTypes },
        new("bedrooms", AttributeKind.Integer) { Min = 0, Max = 50 },
        new("bathrooms", AttributeKind.Integer) { Min = 0, Max = 50 },
        new("size_sqm", AttributeKind.Integer) { Min = 1, Max = 1_000_000, Unit = "m²" },
        new("land_sqm", AttributeKind.Integer) { Min = 1, Max = 100_000_000, Unit = "m²" },
        new("floor", AttributeKind.Integer) { Min = -5, Max = 100 },
        new("parking_spaces", AttributeKind.Integer) { Min = 0, Max = 100 },
        new("year_built", AttributeKind.Integer) { Min = 1800, Max = 2100 },
        new("condition", AttributeKind.Choice) { AllowedValues = ["new", "excellent", "good", "needs_renovation", "under_construction", "shell_and_core"] },
        new("furnished", AttributeKind.Choice) { AllowedValues = ["furnished", "semi_furnished", "unfurnished"] },
        new("payment_terms", AttributeKind.Text) { MaxLength = 200 },
        new("listed_on", AttributeKind.Text) { MaxLength = 40 },
        new("view", AttributeKind.Text) { MaxLength = 100 },
    ];
}
