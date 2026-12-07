using System.Text.Json;
using BaytReel.Core.Checks;
using BaytReel.Core.Listings;
using BaytReel.Core.Verticals;
using BaytReel.Core.Verticals.RealEstate;
using BaytReel.Core.Verticals.RealEstate.Rules;

namespace BaytReel.Core.Tests;

/// <summary>The rules that read a listing's text the way a person would (architecture §4.8, text rules).</summary>
public sealed class TextRuleTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);

    private static readonly VerticalRegistry Verticals = new([new RealEstateVertical()]);

    // Shaped like the pilot's listings: English then Arabic, commission and the office number in the text.
    private const string Batroun = """
        Move-In Ready! Your Perfect Apartment in Batroun Awaits!

        Discover this beautiful fully furnished 175 sqm apartment near Kfaraabida, close to the souks.

        3 Bedrooms
        3 Bathrooms
        Dinning room

        Price: $260,000 + 2.5% Commission

        For more information don't hesitate to contact us: 81000760

        جاهزة للسكن! شقتك المثالية في البترون بانتظارك!

        اكتشف هذه الشقة المؤثثة بالكامل، بمساحة 175 متراً مربعاً.

        3 غرف نوم

        السعر: 260,000 دولار أمريكي + 2.5% عمولة

        لمزيد من المعلومات، لا تترددوا في التواصل معنا: 81000760
        """;

    private static Listing Listing(
        string? title = "3-bedroom apartment for sale in Batroun",
        string? description = null,
        string location = "Batroun Town, Batroun",
        long? bedrooms = 3,
        string? condition = null,
        string? furnished = null,
        string[]? photos = null,
        string?[]? captions = null)
    {
        var attributes = new Dictionary<string, JsonElement>
        {
            ["property_type"] = JsonSerializer.SerializeToElement("apartment"),
            ["size_sqm"] = JsonSerializer.SerializeToElement(175),
            ["floor"] = JsonSerializer.SerializeToElement(2),
        };
        if (bedrooms is { } b)
        {
            attributes["bedrooms"] = JsonSerializer.SerializeToElement(b);
        }

        if (condition is not null)
        {
            attributes["condition"] = JsonSerializer.SerializeToElement(condition);
        }

        if (furnished is not null)
        {
            attributes["furnished"] = JsonSerializer.SerializeToElement(furnished);
        }

        var id = Guid.NewGuid();
        var urls = photos ?? [$"https://cdn.example/{id:N}/1.jpg"];
        return new Listing
        {
            Id = id,
            Vertical = RealEstateVertical.VerticalId,
            Ref = "CD" + Random.Shared.Next(100_000, 999_999),
            DealType = "sale",
            Category = "Apartment",
            Title = title,
            Description = description,
            PriceAmount = 260_000,
            PriceCurrency = "USD",
            Location = location,
            Attributes = attributes,
            ContentHash = "x",
            Photos = urls.Select((u, i) => new ListingPhoto
            {
                ListingId = id, Position = i, SourceUrl = u, Caption = captions?.ElementAtOrDefault(i),
            }).ToList(),
        };
    }

    private static List<FindingDraft> Run(string code, Listing target, params Listing[] others)
    {
        var all = others.Append(target).ToList();
        var context = CheckRunner.BuildContext(all, Verticals, new CheckOptions(), Now);
        return RealEstateRules.All.Single(r => r.Code == code).Check(target, context).ToList();
    }

    [Theory]
    [InlineData("200sqm", "200 m²")]
    [InlineData("200 SQM", "200 m²")]
    [InlineData("160 sq.m", "160 m²")]
    [InlineData("90m2", "90 m²")]
    [InlineData("1,100 square meters", "1,100 m²")]
    public void SizeFormat_SuggestsTheVerticalUnit(string written, string expected)
    {
        var finding = Assert.Single(Run("size_format", Listing(description: $"A bright flat of {written}. Sea view.")));
        Assert.Equal(FindingKind.Confirmed, finding.Kind);
        Assert.Equal("description", finding.Field);
        Assert.Equal(written, finding.CurrentValue);
        Assert.Equal(expected, finding.SuggestedValue);
        Assert.Equal("true", finding.Params["part"]);
    }

    [Fact]
    public void SizeFormat_LeavesSquareMetresAndTitlesTheTitleCheckRewrites()
    {
        Assert.Empty(Run("size_format", Listing(description: "A flat of 200 m² with 2 balconies, 12 sq ft of storage.")));
        // A keyword-list title is rewritten whole by title_format; size_format doesn't add a second change to it.
        Assert.Empty(Run("size_format", Listing(title: "APARTMENT/SALE/BATROUN/380SQM")));
        var finding = Assert.Single(Run("size_format", Listing(title: "380 sqm duplex in Batroun")));
        Assert.Equal(("title", "380 m²"), (finding.Field, finding.SuggestedValue));
    }

    [Fact]
    public void KnownTypo_FixesListingWordsAndKeepsCapitals()
    {
        var findings = Run("known_typo", Listing(title: "3 Paint houses in Batroun", description: "Large APPARTMENT, dinning room, sea veiw."));
        Assert.Equal(
            [("title", "Paint houses", "Penthouses"), ("description", "APPARTMENT", "APARTMENT"), ("description", "dinning room", "dining room"), ("description", "sea veiw", "sea view")],
            findings.Select(f => (f.Field, f.CurrentValue, f.SuggestedValue)).ToList());
        Assert.All(findings, f => Assert.Equal(FindingKind.Confirmed, f.Kind));
        Assert.Empty(Run("known_typo", Listing(description: "Dining room, penthouse, appartement meublé.")));
    }

    [Fact]
    public void ContactInText_RemovesThePhoneAndCommissionLinesWithTheNumberMasked()
    {
        var finding = Assert.Single(Run("contact_in_text", Listing(description: Batroun)));
        Assert.Equal(FindingKind.Confirmed, finding.Kind);
        Assert.Equal("", finding.SuggestedValue);
        Assert.Equal("phone,commission", finding.Params["what"]);
        Assert.Equal("4", finding.Params["lines"]);
        Assert.DoesNotContain("81000760", finding.CurrentValue);
        Assert.Contains("81••••60", finding.CurrentValue);
        Assert.Contains("Price: $260,000 + 2.5% Commission", finding.CurrentValue);
        Assert.Empty(Run("contact_in_text", Listing(description: "Price $350,000. 3 bedrooms, 81 m² terrace.")));
    }

    [Fact]
    public void DetailsContradict_AsksAPersonWhenTextAndFieldsDisagree()
    {
        var condition = Assert.Single(Run("details_contradict", Listing(title: "Under construction apartment in Batroun", condition: "excellent")));
        Assert.Equal((FindingKind.Verify, "attributes.condition", (string?)null), (condition.Kind, condition.Field, condition.SuggestedValue));
        Assert.Equal("Under construction", condition.Params["quote"]);

        Assert.Single(Run("details_contradict", Listing(description: Batroun, condition: "under_construction")));
        Assert.Single(Run("details_contradict", Listing(description: Batroun, furnished: "unfurnished")));
        Assert.Empty(Run("details_contradict", Listing(description: "Semi furnished, unfurnished kitchen.", furnished: "semi_furnished")));

        var bedrooms = Assert.Single(Run("details_contradict", Listing(title: "2 bedrooms apartment in Batroun", bedrooms: 3)));
        Assert.Equal(("attributes.bedrooms", "3"), (bedrooms.Field, bedrooms.CurrentValue));
    }

    [Fact]
    public void VagueLocation_SuggestsTheAgencysOwnAreaTheTextNames()
    {
        var neighbour = Listing(location: "Kfaraabida, Batroun");
        var likely = Assert.Single(Run("vague_location", Listing(description: Batroun, location: "Other in Batroun"), neighbour));
        Assert.Equal((FindingKind.Likely, "Kfaraabida, Batroun"), (likely.Kind, likely.SuggestedValue));

        var verify = Assert.Single(Run("vague_location", Listing(description: "Near the sea.", location: "Other in Batroun"), neighbour));
        Assert.Equal((FindingKind.Verify, (string?)null, "Batroun"), (verify.Kind, verify.SuggestedValue, verify.Params["region"]));
        Assert.Empty(Run("vague_location", Listing(location: "Batroun Town, Batroun")));
    }

    [Fact]
    public void StartingPrice_AsksWhetherThePriceIsAFromPrice()
    {
        var finding = Assert.Single(Run("starting_price", Listing(description: "New project, apartments starting from $260,000.")));
        Assert.Equal((FindingKind.Verify, "starting from"), (finding.Kind, finding.Params["quote"]));
        Assert.Single(Run("starting_price", Listing(description: "شقق ابتداءً من 260,000 دولار")));
        Assert.Empty(Run("starting_price", Listing(description: "2 minutes from the souks.")));
    }

    [Fact]
    public void LanguageMismatch_ComparesTheEnglishAndArabicNumbers()
    {
        Assert.Empty(Run("language_mismatch", Listing(description: Batroun)));
        var finding = Assert.Single(Run("language_mismatch", Listing(description: Batroun.Replace("3 غرف نوم", "4 غرف نوم"))));
        Assert.Equal((FindingKind.Verify, "bedrooms", "3", "4"), (finding.Kind, finding.Params["aspect"], finding.Params["en"], finding.Params["ar"]));
    }

    [Fact]
    public void PhotoLabel_FlagsTheSameWordOnEveryPhotoAndSuggestsAFactsLabel()
    {
        var photos = Enumerable.Range(1, 4).Select(i => $"https://cdn.example/p/{i}.jpg").ToArray();
        var finding = Assert.Single(Run("photo_label", Listing(photos: photos, captions: ["GREAT", "GREAT", "great", "GREAT"])));
        Assert.Equal((FindingKind.Confirmed, "photo_captions", "GREAT"), (finding.Kind, finding.Field, finding.CurrentValue));
        Assert.Equal("3-bedroom apartment for sale in Batroun Town – photo 1 … photo 4", finding.SuggestedValue);

        Assert.Single(Run("photo_label", Listing(captions: ["IMG_2041.jpg"])));
        Assert.Empty(Run("photo_label", Listing(photos: photos, captions: ["Living room", "Kitchen", "Sea view from the balcony", null])));
        Assert.Empty(Run("photo_label", Listing(photos: photos)));
    }

    [Fact]
    public void SharedCover_SuggestsTheFirstRealPhotoAndCatchesBannerNames()
    {
        var olx = "https://confidence-cdn.example/OLX SALE-01_639311951539704120.jpg";
        var listing = Listing(photos: [olx, "https://confidence-cdn.example/43430561_639311951719025509.JPG"]);
        var finding = Assert.Single(Run("shared_cover_photo", listing));
        Assert.Equal((FindingKind.Likely, "banner", "2"), (finding.Kind, finding.Params["reason"], finding.Params["position"]));
        Assert.Equal(listing.Photos[1].SourceUrl, finding.SuggestedValue);
    }

    [Fact]
    public void ACleanBilingualListing_RaisesNoTextFindings()
    {
        const string clean = """
            Bright apartment of 175 m² with 3 bedrooms and a dining room, ready to move in.

            شقة مشمسة بمساحة 175 متراً مربعاً، 3 غرف نوم.
            """;
        var codes = new[] { "size_format", "known_typo", "contact_in_text", "details_contradict", "vague_location", "starting_price", "language_mismatch", "photo_label" };
        Assert.All(codes, code => Assert.Empty(Run(code, Listing(description: clean, condition: "excellent", furnished: "unfurnished"))));
    }
}
