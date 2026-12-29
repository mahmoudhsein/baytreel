using System.Text.RegularExpressions;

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
        "apartment", "duplex", "triplex", "penthouse", "studio", "loft", "chalet", "villa", "house", "townhouse",
        "land", "building", "office", "shop", "showroom", "warehouse", "factory", "commercial", "restaurant", "hotel",
        "farm", "other",
    ];

    public override string Id => VerticalId;

    public override IReadOnlyList<string> DealTypes { get; } = ["sale", "rent"];

    public override string? SizeAttribute => "size_sqm";

    public override Checks.FindingDraft? Review(Listings.Listing listing, string ruleCode, Checks.FindingDraft draft) =>
        RealEstateEvidence.Review(listing, ruleCode, draft);

    public override bool IsApplicableMissingField(Listings.Listing listing, string field)
    {
        var type = Rules.Re.PropertyType(listing);
        if (type == "land")
        {
            if (field is "attributes.bedrooms" or "attributes.bathrooms" or "attributes.floor" or "attributes.furnished"
                or "attributes.condition" or "attributes.year_built")
            {
                return false;
            }

            if (field == "attributes.size_sqm" && !Checks.MissingInformation.IsMissing(listing, "attributes.land_sqm")
                || field == "attributes.land_sqm" && !Checks.MissingInformation.IsMissing(listing, "attributes.size_sqm"))
            {
                return false;
            }
        }

        if (field == "attributes.bedrooms" && (Rules.MissingFieldsRule.IsCommercialCategory(listing)
            || Rules.MissingFieldsRule.IsCommercialDuplex(listing)
            || type is not (null or "studio" or "other") && !Rules.Re.IsResidential(type)))
        {
            return false;
        }

        // A project listing does not provide the parking count of any single advertised unit.
        if (field == "attributes.parking_spaces" && Rules.MissingFieldsRule.IsMultiUnitOffering(listing))
        {
            return false;
        }

        return field != "attributes.floor" || Rules.MissingFieldsRule.ShouldCheckMissingFloor(listing, type);
    }

    public override IReadOnlyList<string> DuplicateMatchAttributes { get; } = ["property_type", "bedrooms", "bathrooms", "floor"];

    public override string? KindAttribute => "property_type";

    /// <summary>Kinds of apartment: a duplex or a penthouse is still an apartment, so neither contradicts "apartment".</summary>
    public static readonly IReadOnlySet<string> ApartmentKinds = new HashSet<string>(["apartment", "duplex", "triplex", "penthouse", "studio", "loft"]);

    /// <summary>Commercial is the agency's broad category, not a conflicting specific property type.</summary>
    private static readonly IReadOnlySet<string> CommercialKinds = new HashSet<string>(
        ["commercial", "office", "shop", "showroom", "warehouse", "factory", "restaurant", "hotel"]);

    private static readonly Regex SpecificHouse = new(
        @"\b(?:detached|stand[\s-]?alone|independent|single[\s-]family)\s+(?:house|home)\b|(?:بيت|منزل)\s+مستقل",
        RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));

    /// <summary>
    /// A generic "house", "بيت" or "منزل" in Lebanese listing prose can just mean a home.
    /// Treat that wording as compatible with an apartment, unless it specifically describes a separate house.
    /// A structured House field is not treated as generic when the text says Apartment.
    /// </summary>
    public bool ConsistentWithText(string otherType, string textType, string? text) =>
        Consistent("property_type", otherType, textType)
        || (Kind(textType) == "house" && Kind(otherType) is { } other && ApartmentKinds.Contains(other)
            && !SpecificHouse.IsMatch(text ?? ""));

    public override bool Consistent(string attribute, string a, string b)
    {
        if (base.Consistent(attribute, a, b))
        {
            return true;
        }

        if (attribute != KindAttribute)
        {
            return false;
        }

        // The free-text category ("Apartment for sale") names a type somewhere in it.
        var (x, y) = (Kind(a), Kind(b));
        return x is not null && y is not null && (x == y
            || (ApartmentKinds.Contains(x) && ApartmentKinds.Contains(y) && (x == "apartment" || y == "apartment"))
            || (CommercialKinds.Contains(x) && CommercialKinds.Contains(y) && (x == "commercial" || y == "commercial")));
    }

    private static string? Kind(string value)
    {
        var text = value.Trim().ToLowerInvariant();
        return text is "بيت" or "منزل" ? "house"
            : PropertyTypes.Contains(text) ? text
            : ApartmentKinds.Concat(PropertyTypes).FirstOrDefault(t => text.Contains(t, StringComparison.Ordinal));
    }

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
