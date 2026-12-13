using System.Text.Json;
using BaytReel.Core.Checks;
using BaytReel.Core.Listings;
using BaytReel.Core.Verticals;
using BaytReel.Core.Verticals.RealEstate;
using BaytReel.Core.Verticals.RealEstate.Rules;

namespace BaytReel.Core.Tests;

/// <summary>
/// Real-looking listings (Confidence-style titles, English and Arabic, rents with yearly prices, land, projects, texts
/// with phone numbers and commission) run through every check and the shared evidence step. None may produce a wrong
/// proposal: a price, deal type or room count the listing's own words contradict, or a suggestion built from a
/// number that describes only one unit of a project.
/// </summary>
public sealed class ReviewAuditTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 9, 0, 0, TimeSpan.Zero);

    private static readonly VerticalRegistry Verticals = new([new RealEstateVertical()]);

    /// <summary>One listing as the sync stored it; <paramref name="Deal"/> is what the site's tag made of it, right or wrong.</summary>
    private sealed record Case(
        string Ref, string Title, string? Description, string? Deal, long? Price, string Type, long? Size = null, long? Bedrooms = null,
        string Location = "Keserouan", string? Wants = null);

    private static readonly Case[] Cases =
    [
        // Rents that came in as Sale, or with yearly prices.
        new("ST142295", "ULTRA-PRIME COMMERCIAL LAND/GHAZIR-KFARHBAB, KESEROUAN/REF#ST142295",
            "For Rent: $90,000 / year + 1 Month Commission\n\n1,400 sqm with an impressive 50-meter facade directly on Ghazir - Kfarhbab main highway. Connected to 2 roads, ultra-prime location with unbeatable visibility and high traffic.", "sale", 7_500, "land", 1_400),
        new("KS142060", "Apartment for rent/ Fully Furnished/Panoramic View/YARZEH-BAABDA/REF#KS142060", "Fully furnished apartment with panoramic view. Call 03 123 456.", "sale", 4_500, "apartment", 220, 3),
        new("LT143637", "Apartment for rent/Ready to move in/Balcony/MKALLES-METN/المكلس/REF#LT143637", "Apartment for rent in Mkalles, balcony, ready to move in.", "rent", 1_200, "apartment", 120, 2, "Metn"),
        new("AR100001", "شقة للايجار في الحمرا/مفروشة", "شقة مفروشة للإيجار في الحمرا، 3 غرف نوم. للتواصل 70 123 456", "sale", 900, "apartment", 140, 3, "Hamra, Beirut"),
        new("OF100002", "Office for rent/Prime location/DEKWANEH-METN", "Office for rent: $36,000 per year, 120 sqm, open space.", "rent", 36_000, "office", 120, null, "Metn"),
        new("OF100003", "Office for rent/Badaro", "Rent: $3,000 per month. 90 sqm open space office in Badaro.", "rent", 3_000, "office", 90, null, "Beirut"),
        new("AP100004", "Apartment for rent/Achrafieh", "One year contract, $12,000 yearly, 2 bedrooms.", "rent", 1_000, "apartment", 110, 2, "Beirut"),
        new("SH100005", "SHOP FOR RENT/SUITABLE FOR VARIOUS COMMERCIAL ACTIVITIES/DEKWANEH-SLAV,METN", "Shop for rent, $1,000 per month, 60 sqm.", "rent", 1_000, "shop", 60, null, "Metn"),
        new("WH100006", "Warehouse for rent/Zouk", "Warehouse 800 sqm, rent $2,500 monthly, loading dock.", "rent", 2_500, "warehouse", 800, null, "Keserouan"),
        new("CH100007", "Chalet for rent/Faraya", "Daily rent $150 per night, 2 bedrooms.", "rent", 150, "chalet", 90, 2, "Keserouan"),
        // Land, per m² and total.
        new("LD100008", "Land for sale/Batroun/sea view", "Land for sale, price: $1,200 per sqm, 800 sqm, buildable.", "sale", 1_200, "land", 800, null, "Batroun"),
        new("LD100009", "Land for sale/Jbeil", "1,000 sqm land, total price $350,000, all papers ready.", "sale", 350_000, "land", 1_000, null, "Jbeil"),
        new("LD100010", "Agricultural land for sale near Byblos", "Agricultural land, 2,000 sqm, asking $5,000.", "sale", 5_000, "land", 2_000, null, "Jbeil"),
        new("LD100011", "أرض للبيع في كسروان", "أرض مساحتها 600 متر، السعر 900 دولار للمتر", "sale", 900, "land", 600, null, "Keserouan"),
        // Projects selling several units.
        new("PR100012", "UNDER-CONSTRUCTION APARTMENTS FOR SALE/FLEXIBLE PAYMENT TERMS/JDAIDE,METN/REF#PR100012", "Apartments from 120 sqm to 250 sqm. Starting from $225,000.", "sale", 225_000, "apartment", 120, 2, "Metn"),
        new("PR100013", "Luxury residences in Batroun", "Units starting from $180,000, 1 to 4 bedrooms. Commission 2%.", "sale", 180_000, "apartment", 95, 1, "Batroun"),
        new("PR100014", "Offices for sale in Dbayeh", "Offices from 60 sqm. Down payment $30,000, installments over 3 years.", "sale", 30_000, "office", 60, null, "Dbayeh, Metn"),
        // Texts with phone numbers and commission.
        new("PH100015", "Apartment for sale/Fatqa", "Spacious 460 sqm apartment, 3 master bedrooms. Commission 2%. Call 71 234 567.", "sale", 510_000, "apartment", 460, 3, "Keserouan"),
        new("PH100016", "Villa for sale/Broummana", "Villa with garden and pool. For more information contact us: 81000760", "sale", 1_350_000, "villa", 600, 5, "Metn"),
        new("PH100017", "Apartment for sale/Kaslik", "Sea view apartment, 3 bedrooms. Commission 2.5% paid by the buyer.", "sale", 360_000, "apartment", 180, 3, "Keserouan"),
        // Plain, correct sales.
        new("SA100018", "Apartment for sale/Achrafieh", "Bright apartment near Sassine Square, 3 bedrooms, 165 sqm.", "sale", 495_000, "apartment", 165, 3, "Beirut"),
        new("SA100019", "شقة للبيع في الكسليك", "شقة مشمسة 140 متراً مربعاً، 3 غرف نوم.", "sale", 270_000, "apartment", 140, 3, "Keserouan"),
        new("SA100020", "Duplex for sale/Dbayeh", "Duplex with terrace, 4 bedrooms, 300 sqm.", "sale", 640_000, "duplex", 300, 4, "Metn"),
        new("SA100021", "Studio for sale/Hamra", "Studio, 40 sqm, price: $95,000 total.", "sale", 95_000, "apartment", 40, 0, "Beirut"),
        new("SA100022", "Building for sale/Mar Mikhael", "Whole building, 6 floors, 1,200 sqm built-up.", "sale", 3_000_000, "building", 1_200, null, "Beirut"),
        new("SA100023", "Farm for sale/Akkar", "Farm with orchards and a house, 20,000 sqm.", "sale", 150_000, "farm", 20_000, null, "Akkar"),
        new("SA100024", "Penthouse for sale/Dbayeh", "Penthouse with private pool, 350 sqm, 4 bedrooms.", "sale", 1_100_000, "penthouse", 350, 4, "Metn"),
        // Awkward wording.
        new("AM100025", "Apartment for sale or for rent/Jounieh", "Apartment available for sale or rent in Jounieh, 2 bedrooms, 110 sqm.", "sale", 190_000, "apartment", 110, 2, "Keserouan"),
        new("AM100026", "Apartment in Jounieh", "Nice apartment, 2 bedrooms.", null, 160_000, "apartment", 100, 2, "Jounieh, Keserouan"),
        new("AM100027", "Apartment/Jounieh/Prime location", "Prime location apartment, 3 bedrooms, 150 sqm.", "sale", 5_000, "apartment", 150, 3, "Keserouan"),
        new("AM100028", "Appartement à louer à Achrafieh", "Appartement meublé, 2 chambres.", "sale", 1_500, "apartment", 100, 2, "Beirut"),
        new("AM100029", "Rental income building for sale/Hamra", "Building with rental income of $60,000 per year, 8 apartments.", "sale", 2_400_000, "building", 900, null, "Beirut"),
        new("AM100030", "Apartment for rent/Ain Saade", "Rent: $2,400 / month, furnished, 3 bedrooms, 200 sqm.", "rent", 2_400, "apartment", 200, 3, "Metn"),
        new("AM100031", "Apartment for rent/Bsalim", "Rent $18,000 per year only, 2 bedrooms.", "rent", 18_000, "apartment", 130, 2, "Metn"),
        new("AM100032", "Land for rent/Zouk", "Land for rent, 3,000 sqm, $50,000 / year, suitable for storage.", "sale", 50_000, "land", 3_000, null, "Keserouan"),
    ];

    private static Listing Build(Case c)
    {
        var id = Guid.NewGuid();
        var attributes = new Dictionary<string, JsonElement> { ["property_type"] = JsonSerializer.SerializeToElement(c.Type) };
        if (c.Size is { } size)
        {
            attributes["size_sqm"] = JsonSerializer.SerializeToElement(size);
        }

        if (c.Bedrooms is { } bedrooms)
        {
            attributes["bedrooms"] = JsonSerializer.SerializeToElement(bedrooms);
        }

        return new Listing
        {
            Id = id,
            Vertical = RealEstateVertical.VerticalId,
            Ref = c.Ref,
            Status = ListingStatus.Active,
            DealType = c.Deal,
            Category = c.Type,
            Title = c.Title,
            Description = c.Description,
            PriceAmount = c.Price,
            PriceCurrency = c.Price is null ? null : "USD",
            Location = c.Location,
            Attributes = attributes,
            ContentHash = c.Ref,
            Photos = [new ListingPhoto { ListingId = id, Position = 0, SourceUrl = $"https://cdn.example/photos/{c.Ref}_{Guid.NewGuid():N}.jpg" }],
            LastSeenAt = Now,
            FirstSeenAt = Now,
        };
    }

    private static List<(Listing Listing, string Code, FindingDraft Draft)> Findings()
    {
        var listings = Cases.Select(Build).ToList();
        var context = CheckRunner.BuildContext(listings, Verticals, new CheckOptions(), Now);
        var vertical = Verticals.Get(RealEstateVertical.VerticalId);
        return listings
            .SelectMany(l => RealEstateRules.All.SelectMany(r => r.Check(l, context).Select(d => (Listing: l, r.Code, Draft: vertical.Review(l, r.Code, d)))))
            .Where(f => f.Draft is not null)
            .Select(f => (f.Listing, f.Code, Draft: f.Draft!))
            .ToList();
    }

    private static readonly string[] Sensitive = ["price_amount", "deal_type", "location", "attributes.size_sqm", "attributes.land_sqm", "attributes.bedrooms", "attributes.bathrooms"];

    [Fact]
    public void ThereAreAtLeastThirtyListings() => Assert.True(Cases.Length >= 30);

    [Fact]
    public void NoFinding_OnPriceDealTypeAreaOrRooms_IsEverASureFix()
    {
        var bad = Findings().Where(f => f.Draft.Kind == FindingKind.Confirmed && f.Draft.Field is not null && Sensitive.Contains(f.Draft.Field)).Select(f => $"{f.Listing.Ref} {f.Code}").ToList();
        Assert.Empty(bad);
    }

    [Fact]
    public void NoListing_GetsAPriceChange_ItsOwnWordsContradict()
    {
        var wrong = new List<string>();
        foreach (var (l, code, d) in Findings().Where(f => f.Draft.Field == "price_amount" && f.Draft.SuggestedValue is not null))
        {
            // A new price is proposed only when the text says the figure is per m² (it then states it next to the price).
            var text = $"{l.Title} {l.Description}";
            if (!System.Text.RegularExpressions.Regex.IsMatch(text, @"per\s+sqm|/\s*sqm|للمتر", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            {
                wrong.Add($"{l.Ref} {code} → {d.SuggestedValue}");
            }
        }

        Assert.Empty(wrong);
    }

    [Fact]
    public void NoListing_GetsADealTypeChange_ItsOwnWordsContradict()
    {
        var wrong = Findings()
            .Where(f => f.Draft.Field == "deal_type" && f.Draft.SuggestedValue is not null
                && PriceMeaning.Deal(f.Listing.Title, f.Listing.Description) != f.Draft.SuggestedValue)
            .Select(f => $"{f.Listing.Ref} {f.Code} → {f.Draft.SuggestedValue}")
            .ToList();
        Assert.Empty(wrong);
    }

    [Fact]
    public void NoProject_IsDescribedWithOneUnitsRoomsOrSize()
    {
        var projects = Cases.Where(c => c.Ref.StartsWith("PR", StringComparison.Ordinal)).Select(c => c.Ref).ToHashSet();
        var wrong = Findings()
            .Where(f => projects.Contains(f.Listing.Ref!) && f.Code != "size_format" && f.Draft.SuggestedValue is { } s && (s.Contains("-bedroom", StringComparison.Ordinal) || s.Contains(" m²", StringComparison.Ordinal)))
            .Select(f => $"{f.Listing.Ref} {f.Code} → {f.Draft.SuggestedValue}")
            .ToList();
        Assert.Empty(wrong);
    }

    [Fact]
    public void NoFinding_ProposesRemovingOrEmptyingAField()
    {
        var wrong = Findings().Where(f => f.Draft.Field is "description" or "title" or "price_amount" && f.Draft.SuggestedValue is "").Select(f => $"{f.Listing.Ref} {f.Code}").ToList();
        Assert.Empty(wrong);
    }

    [Theory]
    [InlineData("ST142295")]
    [InlineData("KS142060")]
    [InlineData("AR100001")]
    [InlineData("AP100004")]
    [InlineData("OF100002")]
    [InlineData("AM100030")]
    [InlineData("AM100031")]
    [InlineData("AM100032")]
    [InlineData("LD100009")]
    [InlineData("LD100011")]
    public void RentsLandAndExplainedPrices_RaiseNoPriceFinding(string reference)
    {
        var priceFindings = Findings()
            .Where(f => f.Listing.Ref == reference && f.Code is "price_per_sqm" or "price_outlier" or "instalment_price" && !(reference == "LD100011" && f.Code == "price_per_sqm"))
            .Select(f => $"{f.Code} {f.Draft.Kind}").ToList();
        Assert.DoesNotContain(priceFindings, _ => true);
    }

    [Fact]
    public void ThePricePerSqm_IsProposedOnlyWhenTheTextSaysSo()
    {
        var found = Findings().Where(f => f.Code == "price_per_sqm").ToDictionary(f => f.Listing.Ref!, f => f.Draft);

        Assert.Equal("540000", found["LD100011"].SuggestedValue);
        Assert.Equal("960000", found["LD100008"].SuggestedValue);
        Assert.DoesNotContain("ST142295", found.Keys);
        Assert.DoesNotContain("LD100009", found.Keys);
    }
}

