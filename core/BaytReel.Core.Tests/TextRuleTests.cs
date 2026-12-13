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

    private static List<FindingDraft> Run(string code, Listing target, params Listing[] others) => Run(code, target, null, others);

    private static List<FindingDraft> Run(string code, Listing target, string[]? agencyPhones, params Listing[] others)
    {
        var all = others.Append(target).ToList();
        var context = CheckRunner.BuildContext(all, Verticals, new CheckOptions(), Now, agencyPhones: CheckRunner.PhoneKeys(agencyPhones));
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

    // One block with dashes for list items, like a site that drops the line breaks (HW143725 on Confidence).
    private const string OneBlock = "Don't miss this rare opportunity to own a spacious 460 sqm apartment in Fatqa at the unbeatable new price of $510,000! "
        + "This high-end 460 sqm apartment is located in a super-prime location, and in a very luxurious building! It consists of: "
        + "- 3 master bedrooms - 5 bathrooms - 1 huge kitchen - 2 salons - 1 living room - 1 dining room More features: - 120 sqm garden "
        + "- 65 sqm terrace - 40 sqm closed terrace - view - Fully Decorated - High-end furnishing and finishing - 2 Underground parking "
        + "+ visitors parking - A place for 2 pergolas - Pond - Commission 2% payable by the buyer. For more information call 71 234 567.";

    [Fact]
    public void ContactInText_FlagsOnlyOtherPhoneNumbers_NeverCommission()
    {
        var finding = Assert.Single(Run("contact_in_text", Listing(description: Batroun)));
        Assert.Equal(FindingKind.Confirmed, finding.Kind);
        Assert.Equal("", finding.SuggestedValue);
        Assert.Equal("phone", finding.Params["what"]);
        Assert.Equal("2", finding.Params["lines"]);
        Assert.DoesNotContain("81000760", finding.CurrentValue);
        Assert.Contains("81••••60", finding.CurrentValue);
        Assert.DoesNotContain("Commission", finding.CurrentValue, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Run("contact_in_text", Listing(description: "Price $350,000. 3 bedrooms, 81 m² terrace.")));
        Assert.Empty(Run("contact_in_text", Listing(description: "Beautiful apartment with a large terrace and a sea view, close to the souks. Commission 2.5% paid by the buyer.")));
    }

    [Fact]
    public void ContactInText_CutsOutOnlyTheSentenceWithTheNumber_NotTheWholeDescription()
    {
        var finding = Assert.Single(Run("contact_in_text", Listing(description: OneBlock)));

        Assert.Equal((FindingKind.Confirmed, ""), (finding.Kind, finding.SuggestedValue));
        Assert.Equal("For more information call 71••••67.", finding.CurrentValue);
        Assert.DoesNotContain("master bedrooms", finding.CurrentValue);
    }

    [Fact]
    public void ContactInText_LeavesTheAgencysOwnNumbersAlone()
    {
        var text = "Spacious flat in Fatqa with a garden and a large terrace, ready to move in. For more information call 71 234 567.";

        // Its profile's phone, written in any form.
        Assert.Empty(Run("contact_in_text", Listing(description: text), ["+961 71 234 567"], []));
        Assert.Single(Run("contact_in_text", Listing(description: text), ["+961 3 999 888"], []));

        // A number the agency prints in three of its listings is its own line, even before the profile has it.
        var others = Enumerable.Range(1, 2).Select(i => Listing(description: $"Flat number {i} with a nice view of the sea and the mountain. Call 71234567.")).ToArray();
        Assert.Empty(Run("contact_in_text", Listing(description: text), others));
        Assert.Single(Run("contact_in_text", Listing(description: text), others[..1]));
    }

    [Fact]
    public void ContactInText_NeverProposesAnEmptyDescription_OrABigBlock()
    {
        // Nothing but the number: removing it would leave no description.
        var onlyPhone = Assert.Single(Run("contact_in_text", Listing(description: "Call 71 234 567")));
        Assert.Equal((FindingKind.Verify, null), (onlyPhone.Kind, onlyPhone.SuggestedValue));

        // One long run of text with the number inside: a person looks, nothing is suggested.
        var block = string.Join(" ", Enumerable.Repeat("Bright spacious apartment with a view of the sea and the mountains", 6)) + " call 71 234 567 anytime";
        var finding = Assert.Single(Run("contact_in_text", Listing(description: block)));
        Assert.Equal((FindingKind.Verify, null), (finding.Kind, finding.SuggestedValue));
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
        var codes = new[] { "size_format", "known_typo", "contact_in_text", "details_contradict", "vague_location", "starting_price", "language_mismatch" };
        Assert.All(codes, code => Assert.Empty(Run(code, Listing(description: clean, condition: "excellent", furnished: "unfurnished"))));
    }

    // --- Text against fields (the cross-checks): they ask a person to look and never suggest a value, except for a
    // detail the text states and an empty field lacks.

    [Fact]
    public void AreaVsText_AsksAPersonToCheck_ButNotForRoundingOrATotal()
    {
        var finding = Assert.Single(Run("area_vs_text", Listing(description: "A bright 232 sqm apartment.")));
        Assert.Equal((FindingKind.Verify, "attributes.size_sqm", (string?)null, "175", "232"),
            (finding.Kind, finding.Field, finding.SuggestedValue, finding.Params["field"], finding.Params["text"]));

        // Within 3% is rounding; the field may be the sum of the apartment and its terrace.
        Assert.Empty(Run("area_vs_text", Listing(description: "A bright 176 sqm apartment.")));
        Assert.Empty(Run("area_vs_text", Listing(description: "A 120 sqm apartment with a 55 sqm terrace.")));

        // A garden that makes no total: still only a check, and the finding says another area was named.
        var other = Assert.Single(Run("area_vs_text", Listing(description: "A 120 sqm apartment, plus a 400 sqm garden.")));
        Assert.Equal(("true", (string?)null), (other.Params["other"], other.SuggestedValue));
    }

    [Fact]
    public void CountsVsText_ComparesBedroomsAndBathroomsWithTheDescription()
    {
        var listing = Listing(description: "Lovely flat with 4 bedrooms and 3 bathrooms.");
        listing.Attributes["bathrooms"] = JsonSerializer.SerializeToElement(2);
        var drafts = Run("counts_vs_text", listing);
        Assert.Equal(["attributes.bathrooms", "attributes.bedrooms"], drafts.Select(d => d.Field).Order());
        Assert.All(drafts, d => Assert.Equal((FindingKind.Verify, (string?)null), (d.Kind, d.SuggestedValue)));

        var arabic = Listing(description: "فيلا مفروشة فيها 9 حمامات");
        arabic.Attributes["bathrooms"] = JsonSerializer.SerializeToElement(7);
        Assert.Equal("9", Assert.Single(Run("counts_vs_text", arabic)).Params["text"]);

        var same = Listing(description: "Lovely flat with 3 bedrooms.");
        Assert.Empty(Run("counts_vs_text", same));
    }

    [Fact]
    public void LocationVsTitle_FlagsAnotherPlace_ButNotASpellingVariantOrAnAlias()
    {
        var finding = Assert.Single(Run("location_vs_title", Listing(title: "Office for rent in Antelias", location: "Zalka")));
        Assert.Equal((FindingKind.Verify, "location", "Antelias"), (finding.Kind, finding.Field, finding.Params["place"]));

        Assert.Empty(Run("location_vs_title", Listing(title: "Apartment for sale in Broummana", location: "Broumana, Metn")));
        Assert.Empty(Run("location_vs_title", Listing(title: "Apartment for sale in Batroun")));
        Assert.Empty(Run("location_vs_title", Listing(title: "فيلا للبيع في جونيه", location: "Jounieh")));
    }

    [Fact]
    public void TypeVsTitle_FlagsAnotherKindOfProperty_ButNotAMoreSpecificOne()
    {
        var house = Assert.Single(Run("type_vs_title", Listing(title: "House for Rent in Batroun")));
        Assert.Equal((FindingKind.Verify, "attributes.property_type", "house", "apartment"),
            (house.Kind, house.Field, house.Params["title"], house.Params["type"]));

        Assert.Empty(Run("type_vs_title", Listing(title: "Stone-finished duplex in Batroun")));
        Assert.Empty(Run("type_vs_title", Listing(title: "Apartment with land in Batroun")));
        Assert.Empty(Run("type_vs_title", Listing(title: "Penthouse for sale in Batroun")));
    }

    [Fact]
    public void PriceVsText_FlagsAStatedPriceThatDiffers_ButNotACommissionOrAnInstalment()
    {
        var finding = Assert.Single(Run("price_vs_text", Listing(description: "Priced attractively. Price: USD 240,000")));
        Assert.Equal((FindingKind.Verify, "price_amount", "240,000"), (finding.Kind, finding.Field, finding.Params["text"]));

        Assert.Empty(Run("price_vs_text", Listing(description: Batroun)));
        Assert.Empty(Run("price_vs_text", Listing(description: "Price: $20,000 down payment, then monthly payments.")));
    }

    [Fact]
    public void DetailInText_SuggestsWhatTheTextStates_ForFieldsTheAgencyCarries()
    {
        var carrier = Listing();
        carrier.Attributes["land_sqm"] = JsonSerializer.SerializeToElement(500);
        carrier.Attributes["parking_spaces"] = JsonSerializer.SerializeToElement(1);
        carrier.Attributes["furnished"] = JsonSerializer.SerializeToElement("unfurnished");
        var target = Listing(description: "Semi-furnished, 2 parking spaces. 1,500 sqm of land.");

        var drafts = Run("detail_in_text", target, carrier);
        Assert.Equal(
            [("attributes.furnished", "semi_furnished"), ("attributes.land_sqm", "1500"), ("attributes.parking_spaces", "2")],
            drafts.Select(d => (d.Field!, d.SuggestedValue!)).OrderBy(d => d.Item1));
        // A field the agency's listings never carry is not asked for.
        Assert.Empty(Run("detail_in_text", target));
    }

    [Fact]
    public void KnownTypo_AlsoCatchesSwappedLettersAndArabicTitleMistakes()
    {
        var swapped = Assert.Single(Run("known_typo", Listing(title: "Apartmnet for sale in Batroun")));
        Assert.Equal(("Apartmnet", "Apartment"), (swapped.CurrentValue, swapped.SuggestedValue));
        var arabic = Assert.Single(Run("known_typo", Listing(title: "متب قيد الانشاء في انطلياس")));
        Assert.Equal(("متب", "مكتب"), (arabic.CurrentValue, arabic.SuggestedValue));
        // One letter off can be another real word ("vocation"): only swaps and listed mistakes count.
        Assert.Empty(Run("known_typo", Listing(description: "Vocation homes, barking space.")));
    }
}
