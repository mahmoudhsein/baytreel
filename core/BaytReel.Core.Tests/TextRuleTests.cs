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

    /// <summary>What staff would see: the rule's drafts after the shared evidence step.</summary>
    private static List<FindingDraft> Reviewed(string code, Listing target, params Listing[] others) =>
        Run(code, target, others).Select(d => Verticals.Get(target.Vertical).Review(target, code, d)).OfType<FindingDraft>().ToList();

    private static List<FindingDraft> Run(string code, Listing target, params Listing[] others)
    {
        var all = others.Append(target).ToList();
        var context = CheckRunner.BuildContext(all, Verticals, new CheckOptions(), Now);
        return RealEstateRules.All.Single(r => r.Code == code).Check(target, context).ToList();
    }

    [Theory]
    [InlineData("200sqm")]
    [InlineData("200 SQM")]
    [InlineData("160 sq.m")]
    [InlineData("90m2")]
    [InlineData("1,100 square meters")]
    public void SizeNotation_IsNotAStandaloneFinding(string written)
    {
        var flat = Listing(description: $"A bright flat of {written}. Sea view.");
        flat.Attributes.Remove("size_sqm");
        var context = CheckRunner.BuildContext([flat], Verticals, new CheckOptions(), Now);
        Assert.DoesNotContain(RealEstateRules.All, rule => rule.Code == "size_format");
        Assert.DoesNotContain(RealEstateRules.All.SelectMany(r => r.Check(flat, context)),
            finding => finding.CurrentValue == written && finding.SuggestedValue?.EndsWith(" m²", StringComparison.Ordinal) == true);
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

    private static Listing Land(string? description, string? title = "Ultra-prime commercial land in Ghazir")
    {
        var land = Listing(title: title, description: description);
        land.PriceAmount = 7_500;
        land.Attributes["size_sqm"] = JsonSerializer.SerializeToElement(1_400);
        return land;
    }

    [Theory]
    [InlineData("Ultra-prime commercial land in Ghazir. Price: $7,500 per sqm.")]
    [InlineData("Land for sale, 7500$/sqm, negotiable")]
    [InlineData("Price per meter: 7,500 USD")]
    [InlineData("السعر 7500 دولار للمتر المربع")]
    public void PricePerSqm_TheTextSaysPerMetre_IsConfirmedWithTheTotalSuggested(string description)
    {
        var finding = Assert.Single(Run("price_per_sqm", Land(description)));

        Assert.Equal((FindingKind.Confirmed, "10500000", "text"), (finding.Kind, finding.SuggestedValue, finding.Params["basis"]));
        Assert.NotEmpty(finding.Params["quote"]);
    }

    [Theory]
    [InlineData("Ultra-prime land. Total price $7,500, a bargain for the area.")]
    [InlineData("The whole land for $7,500 only.")]
    [InlineData("السعر الإجمالي 7500 دولار")]
    public void PricePerSqm_TheTextSaysTotal_RaisesNothing(string description) =>
        Assert.Empty(Run("price_per_sqm", Land(description)));

    [Fact]
    public void PricePerSqm_NoWording_OnlyAsksAPersonToCheck_AndAnotherFigurePerMetreProvesNothing()
    {
        // The real case: ST142295, $7,500 for 1,400 m² of land.
        var plain = Assert.Single(Run("price_per_sqm", Land("Ultra-prime commercial land in Ghazir-Kfarhbab, Keserouan.")));
        Assert.Equal((FindingKind.Verify, null, "numbers"), (plain.Kind, plain.SuggestedValue, plain.Params["basis"]));

        var other = Assert.Single(Run("price_per_sqm", Land("Price $7,500. Similar lands nearby sell at $900 per sqm. Flat access road and a clear sea view from the plot.")));
        Assert.Equal(FindingKind.Verify, other.Kind);
    }

    // The real description of ST142295 on Confidence: a rent of $90,000 a year, so the stored $7,500 is the monthly rent.
    private const string St142295 = "For Rent: $90,000 / year + 1 Month Commission\n\n1,400 sqm with an impressive 50-meter facade directly on Ghazir - Kfarhbab main highway. Connected to 2 roads, ultra-prime location with unbeatable visibility and high traffic.";

    [Theory]
    [InlineData("sale")]
    [InlineData("rent")]
    public void TheEvidenceStep_ST142295_RentPerYear_ExplainsThePrice_SoNoPriceChangeIsProposed(string storedDeal)
    {
        var land = Land(St142295, "ULTRA-PRIME COMMERCIAL LAND/GHAZIR-KFARHBAB, KESEROUAN/REF#ST142295");
        land.DealType = storedDeal;

        // The rules alone would raise it (a small price over a big size)...
        Assert.Equal(storedDeal == "sale", Run("price_per_sqm", land).Count > 0);
        // ...but nothing is shown once the listing's own words are read.
        foreach (var code in new[] { "price_per_sqm", "price_outlier", "deal_type_price", "instalment_price" })
        {
            Assert.Empty(Reviewed(code, land));
        }
    }

    [Fact]
    public void TheEvidenceStep_DealTypePrice_OnlyKeepsWhatTheTextBacks()
    {
        Listing Flat(string? title, string? description, string deal = "sale", long price = 1_200)
        {
            var l = Listing(title: title, description: description);
            l.DealType = deal;
            l.PriceAmount = price;
            return l;
        }

        // The text says rent: a sale at a rent price is backed by it, and the suggestion stays (a deal type is never a sure fix).
        var proven = Assert.Single(Reviewed("deal_type_price", Flat("Apartment in Hamra", "For Rent: furnished, 2 bedrooms.")));
        Assert.Equal((FindingKind.Likely, "rent"), (proven.Kind, proven.SuggestedValue));

        // The text says sale, the number looks like a rent: a person checks, nothing is suggested, and the reason is shown.
        var mixed = Assert.Single(Reviewed("deal_type_price", Flat("Apartment for sale in Hamra", null)));
        Assert.Equal((FindingKind.Verify, null, "text_supports_current"), (mixed.Kind, mixed.SuggestedValue, mixed.Params["reason"]));

        // The text says nothing: also only "needs checking".
        var silent = Assert.Single(Reviewed("deal_type_price", Flat("Apartment in Hamra", null)));
        Assert.Equal((FindingKind.Verify, null, "no_text_evidence"), (silent.Kind, silent.SuggestedValue, silent.Params["reason"]));

        // A rent at a sale price, with a yearly figure in the text that matches it, is explained.
        Assert.Empty(Reviewed("deal_type_price", Flat("Office in Badaro", "Rent: $180,000 per year.", "rent", 180_000)));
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
        var likely = Assert.Single(Run("vague_location", Listing(description: "A bright apartment in Kfaraabida, close to the souks.", location: "Other in Batroun"), neighbour));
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

    [Theory]
    [InlineData("OLX SALE-01_639311951539704120.jpg")]
    [InlineData("banner.jpg")]
    [InlineData("logo.jpg")]
    [InlineData("for-sale.jpg")]
    [InlineData("for-rent.jpg")]
    public void BrandedCoverNames_DoNotProveAnInvalidPropertyPhoto(string file)
    {
        var cover = $"https://confidence-cdn.example/{file}";
        var listing = Listing(photos: [cover, "https://confidence-cdn.example/43430561_639311951719025509.JPG"]);
        Assert.Empty(Run("shared_cover_photo", listing));
        var others = Enumerable.Range(0, 5).Select(i => Listing(photos: [$"https://confidence-cdn.example/{i}/{file}"])).ToArray();
        Assert.Empty(Run("shared_cover_photo", listing, others));
    }

    [Fact]
    public void ReusedCover_RequiresReviewWithoutSuggestingADifferentPhoto()
    {
        const string cover = "https://cdn.example/banner.jpg";
        var listing = Listing(photos: [cover, "https://cdn.example/other.jpg"]);
        var others = Enumerable.Range(0, 4).Select(i => Listing(photos: [cover], location: $"Area {i}")).ToArray();
        var finding = Assert.Single(Run("shared_cover_photo", listing, others));
        Assert.Equal((FindingKind.Verify, "shared", "5"), (finding.Kind, finding.Params["reason"], finding.Params["count"]));
        Assert.Null(finding.SuggestedValue);
        Assert.False(finding.Params.ContainsKey("position"));
    }

    [Theory]
    [InlineData("Apartment for sale", "rendering.jpg")]
    [InlineData("New project apartments for sale", "cover.jpg")]
    public void ReusedProjectCover_IsNotFlagged(string title, string file)
    {
        var cover = $"https://cdn.example/{file}";
        var listing = Listing(title: title, photos: [cover]);
        var others = Enumerable.Range(0, 4).Select(_ => Listing(title: title, photos: [cover])).ToArray();
        Assert.Empty(Run("shared_cover_photo", listing, others));
    }

    [Fact]
    public void ACleanBilingualListing_RaisesNoTextFindings()
    {
        const string clean = """
            Bright apartment of 175 m² with 3 bedrooms and a dining room, ready to move in.

            شقة مشمسة بمساحة 175 متراً مربعاً، 3 غرف نوم.
            """;
        var codes = new[] { "known_typo", "details_contradict", "vague_location", "starting_price", "language_mismatch" };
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

    [Theory]
    [InlineData("3 bedrooms + 1 master bedroom", 4, null)]
    [InlineData("3 bedrooms + 1 master bedroom", 3, "4")]
    [InlineData("1 master bedroom and 3 bedrooms", 3, "4")]
    [InlineData("3 bedrooms, 1 master bedroom", 4, null)]
    [InlineData("3 bedrooms, 1 master bedroom", 3, null)]
    [InlineData("3 bedrooms including 1 master bedroom", 3, null)]
    [InlineData("3 bedrooms including 1 master bedroom", 4, "3")]
    [InlineData("3 bedrooms (1 master)", 3, null)]
    [InlineData("3 bedrooms\n1 master bedroom", 4, null)]
    [InlineData("1 master bedroom", 4, null)]
    [InlineData("3 bedrooms", 4, "3")]
    [InlineData("1 to 4 bedrooms", 3, null)]
    [InlineData("٣ غرف نوم + ١ غرفة نوم رئيسية", 4, null)]
    [InlineData("٣ غرف نوم + ١ غرفة نوم رئيسية", 3, "4")]
    public void BedroomTotals_AccountForMasterBedroomsWithoutGuessing(string description, int bedrooms, string? mismatch)
    {
        var listing = Listing(title: "Stone house for sale", description: description, bedrooms: bedrooms);
        var findings = Run("counts_vs_text", listing);
        if (mismatch is null)
        {
            Assert.Empty(findings);
        }
        else
        {
            var finding = Assert.Single(findings);
            Assert.Equal(mismatch, finding.Params["text"]);
            Assert.Equal(FindingKind.Verify, finding.Kind);
            Assert.Null(finding.SuggestedValue);
        }
    }

    [Fact]
    public void MasterBreakdowns_DoNotCauseFalseTitleOrLanguageConflicts()
    {
        var listing = Listing(title: "3-bedroom house", description: "3 bedrooms + 1 master bedroom.\n٤ غرف نوم", bedrooms: 4);
        Assert.DoesNotContain(Run("details_contradict", listing), d => d.Field == "attributes.bedrooms");
        Assert.DoesNotContain(Run("fact_conflict", listing), d => d.Field == "attributes.bedrooms");
        Assert.DoesNotContain(Run("language_mismatch", listing), d => d.Params.GetValueOrDefault("aspect") == "bedrooms");
    }

    [Theory]
    [InlineData("Luxury Apartment in Vintage Building for Rent/Open & Closed Terraces/Partial Sea View/MANARA,BEIRUT/المنارة/REF#HL142036 !", "Manara, Beirut")]
    [InlineData("Bright Duplex with Huge Terrace & Open Spaces For Sale in Ain Saade REF#PH131156", "Ain Saadeh, Metn")]
    [InlineData("A beautiful and elegant duplex apartment located in Ain Remaneh REF#JS139949", "Ain El Remmaneh, Baabda")]
    [InlineData("A luxurious Fully-furnished and Equipped Apartment for Rent in Adma REF#BT97899", "Adma w Dafnah, Keserouan")]
    [InlineData("Semi-Detached Property for Sale in Wajh El Hajar - Batroun/وجه الحجر - البترون/REF#RI141065 !", "Other in Batroun, Batroun")]
    public void LocationVsTitle_DoesNotFlagStagingFalsePositives(string title, string location)
        => Assert.Empty(Run("location_vs_title", Listing(title: title, location: location)));

    [Fact]
    public void LocationVsTitle_StillFlagsADifferentCatalogArea_AndCatchAllIsReviewedSeparately()
    {
        var known = Listing(title: "Apartment", location: "Kfaraabida, Batroun");
        var mismatch = Assert.Single(Run("location_vs_title",
            Listing(title: "Apartment in Kfaraabida REF#AB123456", location: "Batroun Town, Batroun"), known));
        Assert.Equal("Kfaraabida", mismatch.Params["place"]);
        var vague = Listing(title: "Apartment in Kfaraabida", location: "Other in Batroun, Batroun");
        Assert.Empty(Run("location_vs_title", vague, known));
        Assert.Single(Run("vague_location", vague, known));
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
        var house = Assert.Single(Run("type_vs_title", Listing(title: "Detached house for Rent in Batroun")));
        Assert.Equal((FindingKind.Verify, "attributes.property_type", "house", "apartment"),
            (house.Kind, house.Field, house.Params["title"], house.Params["type"]));

        Assert.Empty(Run("type_vs_title", Listing(title: "House for Rent in Batroun")));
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
