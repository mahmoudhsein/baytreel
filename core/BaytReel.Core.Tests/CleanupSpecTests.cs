using System.Text.Json;
using BaytReel.Core.Checks;
using BaytReel.Core.Listings;
using BaytReel.Core.Verticals;
using BaytReel.Core.Verticals.RealEstate;
using BaytReel.Core.Verticals.RealEstate.Rules;

namespace BaytReel.Core.Tests;

/// <summary>
/// The acceptance fixtures of the BaytReel Cleanup Rule Spec v0.1 (section 3), one test per fixture, for the rules the
/// spec keeps (photo alt text and phone/commission were removed on purpose). A fixture is named after its rule.
/// </summary>
public sealed class CleanupSpecTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);

    private static readonly VerticalRegistry Verticals = new([new RealEstateVertical()]);

    private static Listing Listing(
        string? title = "Apartment for sale in Batroun",
        string? description = null,
        string location = "Batroun Town, Batroun",
        string? type = "apartment",
        long? size = 160,
        long? bedrooms = null,
        string? condition = null,
        string? furnished = null,
        long? price = 350_000,
        string? @ref = null,
        string? dealType = "sale",
        string[]? photos = null)
    {
        var attributes = new Dictionary<string, JsonElement>();
        void Set(string name, object? value)
        {
            if (value is not null)
            {
                attributes[name] = JsonSerializer.SerializeToElement(value);
            }
        }

        Set("property_type", type);
        Set("size_sqm", size);
        Set("bedrooms", bedrooms);
        Set("condition", condition);
        Set("furnished", furnished);
        var id = Guid.NewGuid();
        return new Listing
        {
            Id = id,
            Vertical = RealEstateVertical.VerticalId,
            Ref = @ref ?? "AB" + Random.Shared.Next(100_000, 999_999),
            DealType = dealType,
            Category = "Apartment",
            Title = title,
            Description = description,
            PriceAmount = price,
            PriceCurrency = "USD",
            Location = location,
            Attributes = attributes,
            ContentHash = "x",
            Photos = (photos ?? [$"https://cdn.example/{id:N}/1.jpg"]).Select((u, i) => new ListingPhoto { ListingId = id, Position = i, SourceUrl = u }).ToList(),
        };
    }

    private static List<FindingDraft> Run(string code, Listing target, params Listing[] others)
    {
        var context = CheckRunner.BuildContext(others.Append(target).ToList(), Verticals, new CheckOptions(), Now);
        return RealEstateRules.All.Single(r => r.Code == code).Check(target, context)
            .Select(d => Verticals.Get(target.Vertical).Review(target, code, d)).OfType<FindingDraft>().ToList();
    }

    // ---- REF-001

    [Theory]
    [InlineData("#CD143144", "CD143144")]
    [InlineData("REF#AB0012", "AB0012")]
    [InlineData("AB-0012", "AB-0012")]
    public void Ref001_OnlyTheWrapperGoes_ZerosAndHyphensStay(string written, string expected) =>
        Assert.Equal(expected, ListingStore.NormalizeRef(written));

    [Fact]
    public void Ref001_TwoRecordsThatMeetAfterTheWrapperGoes_AreACollisionToConfirm_NotAMergeOrAWrite()
    {
        var a = Listing(@ref: ListingStore.NormalizeRef("#CD143144"));
        var b = Listing(@ref: ListingStore.NormalizeRef("CD143144"));
        var finding = Assert.Single(Run("duplicate_ref", a, b));

        Assert.Equal((FindingKind.Verify, (string?)null), (finding.Kind, finding.SuggestedValue));
        Assert.Equal([b.Id], finding.Evidence["listings"].Deserialize<List<Guid>>());
    }

    // ---- SIZE-001

    [Theory]
    [InlineData("160SQM apartment", "160SQM", "160 m²")]
    [InlineData("380 sqm duplex", "380 sqm", "380 m²")]
    [InlineData("160.5 SQM", "160.5 SQM", "160.5 m²")]
    public void Size001_OnlyTheNotationChanges(string text, string quote, string expected)
    {
        var finding = Assert.Single(Run("size_format", Listing(title: text, size: null)));
        Assert.Equal((FindingKind.Confirmed, quote, expected), (finding.Kind, finding.CurrentValue, finding.SuggestedValue));
    }

    [Theory]
    [InlineData("160 sq ft apartment")]
    [InlineData("160 apartment")]
    [InlineData("REF160SQM123")]
    public void Size001_SquareFeetBareNumbersAndCodes_GiveNoSuggestion(string text) =>
        Assert.Empty(Run("size_format", Listing(title: text, size: null)));

    [Fact]
    public void Size001_ATitleAreaAgainstADifferentInternalArea_IsFact001_AndNeverASureFix()
    {
        var listing = Listing(title: "160SQM apartment", size: 180);

        var format = Assert.Single(Run("size_format", listing));
        Assert.Equal((FindingKind.Likely, "160 m²"), (format.Kind, format.SuggestedValue)); // notation only, never "approve all"
        Assert.Equal(FindingKind.Verify, Assert.Single(Run("area_vs_text", listing)).Kind); // the conflict goes to a person
    }

    // ---- TITLE-001

    [Fact]
    public void Title001_AKeywordTitle_BecomesASentenceWithTheSameWords()
    {
        var shop = Listing(title: "GROUND FLOOR SHOP FOR RENT/HIGH CEILING/MTAYLEB", type: "shop");
        var finding = Assert.Single(Run("title_format", shop));
        Assert.Equal((FindingKind.Likely, "Ground-floor shop for rent with high ceiling – Mtayleb"), (finding.Kind, finding.SuggestedValue));
    }

    [Fact]
    public void Title001_WithNoBedroomEvidence_TheRewriteDoesNotAddBedrooms()
    {
        var finding = Assert.Single(Run("title_format", Listing(title: "APARTMENT / SALE / BATROUN / SEA VIEW", bedrooms: null)));
        Assert.DoesNotContain("bedroom", finding.SuggestedValue!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("4", finding.SuggestedValue!, StringComparison.Ordinal);
    }

    [Fact]
    public void Title001_UnderConstruction_IsKept()
    {
        var finding = Assert.Single(Run("title_format", Listing(title: "APARTMENT / SALE / BATROUN / UNDER CONSTRUCTION", bedrooms: 2)));
        Assert.StartsWith("Under-construction 2-bedroom apartment", finding.SuggestedValue);
        // The same when only the description says it.
        var other = Assert.Single(Run("title_format", Listing(title: "APARTMENT / SALE / BATROUN / SEA VIEW", description: "Apartment under construction, delivery in 2027.")));
        Assert.StartsWith("Under-construction", other.SuggestedValue);
    }

    [Fact]
    public void Title001_ABilingualTitle_IsNeverRewrittenAwayFromArabic()
    {
        var finding = Assert.Single(Run("title_format", Listing(title: "APARTMENT / SALE / BATROUN / SEA VIEW / البترون شقة للبيع")));
        Assert.Equal((FindingKind.Verify, (string?)null), (finding.Kind, finding.SuggestedValue));
        // Mixed languages alone are not a problem.
        Assert.Empty(Run("title_format", Listing(title: "Apartment for sale in Batroun شقة للبيع في البترون")));
    }

    // ---- TEXT-001

    [Fact]
    public void Text001_BeautifullyApartment_IsACandidate_NotAFactChange()
    {
        var finding = Assert.Single(Run("text_wording", Listing(title: "Beautifully apartment in Batroun")));
        Assert.Equal((FindingKind.Likely, "Beautifully apartment", "Beautiful apartment"), (finding.Kind, finding.CurrentValue, finding.SuggestedValue));
        Assert.Equal("true", finding.Params["part"]);
    }

    [Fact]
    public void Text001_TwoMineFromTheBeach_AsksWhetherMinutesWereMeant_WithNoValue()
    {
        var finding = Assert.Single(Run("text_wording", Listing(description: "Apartment 2 mine from Public Beach.")));
        Assert.Equal((FindingKind.Verify, (string?)null, "minutes", "2 mine from"), (finding.Kind, finding.SuggestedValue, finding.Params["aspect"], finding.CurrentValue));
        Assert.Empty(Run("text_wording", Listing(description: "Apartment 2 minutes from Public Beach.")));
    }

    [Fact]
    public void Text001_PaintHousesWithTownhousesInArabic_IsAnAmbiguity_NotPenthouses()
    {
        var listing = Listing(title: "3 Paint houses in Batroun", description: "Three modern units.\n\nثلاثة تاون هاوس في البترون", type: null);

        var ask = Assert.Single(Run("text_wording", listing));
        Assert.Equal((FindingKind.Verify, (string?)null, "paint_house"), (ask.Kind, ask.SuggestedValue, ask.Params["aspect"]));
        Assert.Empty(Run("known_typo", listing)); // no automatic "penthouses"
        Assert.Null(Assert.Single(Run("title_format", Listing(title: "3 PAINT HOUSES FOR SALE/BATROUN/SEA VIEW", description: "تاون هاوس", type: null))).SuggestedValue);
    }

    [Fact]
    public void Text001_PaintHousesWithNothingAgainstIt_StaysTheKnownSlip()
    {
        var finding = Assert.Single(Run("known_typo", Listing(title: "3 Paint houses in Batroun")));
        Assert.Equal("Penthouses", finding.SuggestedValue);
        Assert.Empty(Run("text_wording", Listing(title: "3 Paint houses in Batroun")));
    }

    [Fact]
    public void Text001_PlaceNamesReferencesAndNumbers_AreLeftAlone()
    {
        var clean = Listing(title: "Apartment AB0012 in Batroun", description: "Batroun, 160 m², AB0012, 2 minutes from the beach.");
        Assert.Empty(Run("text_wording", clean));
        Assert.Empty(Run("known_typo", clean));
    }

    // ---- IMG-COVER-001

    [Fact]
    public void ImgCover001_ABannerCoverWithARealPhoto_IsASwitch_ByImageAddress()
    {
        var listing = Listing(photos: ["https://cdn.example/OLX SALE-01.jpg", "https://cdn.example/living-room.jpg"]);
        var finding = Assert.Single(Run("shared_cover_photo", listing));
        Assert.Equal((FindingKind.Likely, "https://cdn.example/living-room.jpg"), (finding.Kind, finding.SuggestedValue)); // identity, never "photo 2"
    }

    [Fact]
    public void ImgCover001_AWatermarkedPropertyPhoto_IsNotABanner() =>
        Assert.Empty(Run("shared_cover_photo", Listing(photos: ["https://cdn.example/watermark-living-room.jpg", "https://cdn.example/2.jpg"])));

    [Fact]
    public void ImgCover001_ADevelopmentRendering_IsNotAskedToBeARealPhoto()
    {
        var rendering = "https://cdn.example/project/rendering-front_1.jpg";
        var units = Enumerable.Range(0, 6).Select(_ => Listing(photos: [rendering])).ToArray();
        Assert.Empty(Run("shared_cover_photo", units[0], units[1..]));
    }

    [Fact]
    public void ImgCover001_ABannerWithNothingElseToShow_OnlyAsksAPerson()
    {
        var finding = Assert.Single(Run("shared_cover_photo", Listing(photos: ["https://cdn.example/OLX SALE-01.jpg"])));
        Assert.Equal((FindingKind.Verify, (string?)null), (finding.Kind, finding.SuggestedValue));
    }

    // ---- FACT-001

    [Fact]
    public void Fact001_TitleUnderConstruction_AgainstConditionReady_ShowsBothPassages()
    {
        var finding = Assert.Single(Run("details_contradict", Listing(title: "Under construction apartment in Batroun", condition: "excellent")));
        Assert.Equal((FindingKind.Verify, (string?)null, "Under construction", "excellent"), (finding.Kind, finding.SuggestedValue, finding.Params["quote"], finding.CurrentValue));
        // And the two texts against each other.
        var texts = Assert.Single(Run("fact_conflict", Listing(title: "Under construction apartment in Batroun", description: "Ready to move in, 2 bedrooms.")));
        Assert.Equal(("condition", "title", "Under construction", "description", "Ready to move in"), (texts.Params["aspect"], texts.Params["a"], texts.Params["aText"], texts.Params["b"], texts.Params["bText"]));
        Assert.Null(texts.SuggestedValue);
    }

    [Fact]
    public void Fact001_InternalAreaAndATerrace_AreNoConflict()
    {
        var listing = Listing(title: "160 m² apartment in Batroun", description: "A 160 m² apartment with a 20 m² terrace.", size: 160);
        Assert.Empty(Run("fact_conflict", listing));
        Assert.Empty(Run("area_vs_text", listing));
    }

    [Fact]
    public void Fact001_AProjectWithSeveralKindsOfUnits_IsAmbiguousScope_NotATypeConflict()
    {
        var project = Listing(title: "Apartment in Batroun", description: "A project of apartments and townhouses with sea views.", type: "apartment");
        Assert.Empty(Run("fact_conflict", project));
        Assert.Empty(Run("fact_conflict", Listing(title: "Apartment in Batroun", description: "Units: apartment and townhouse, various sizes.")));
    }

    [Fact]
    public void Fact001_ADifferentKindOrDeal_InTheDescription_IsAConflictWithBothPassages()
    {
        var type = Assert.Single(Run("fact_conflict", Listing(title: "Beautiful home in Batroun", description: "Stand-alone villa with garden.", type: "apartment")));
        Assert.Equal(("type", "field", "apartment", "description", "villa"), (type.Params["aspect"], type.Params["a"], type.Params["aText"], type.Params["b"], type.Params["bText"]));

        var deal = Assert.Single(Run("fact_conflict", Listing(title: "Apartment for rent in Batroun", description: "Bright flat.", dealType: "sale", price: 300_000)));
        Assert.Equal(("purpose", "sale", "for rent"), (deal.Params["aspect"], deal.Params["aText"], deal.Params["bText"]));
        Assert.All([type, deal], d => Assert.Null(d.SuggestedValue)); // a contradiction never guesses a replacement
    }

    [Fact]
    public void Fact001_MissingOrUnknownData_NeverMakesAConflict()
    {
        Assert.Empty(Run("fact_conflict", Listing(title: "Apartment in Batroun", description: "Bright flat.", type: null, dealType: null, condition: null)));
        Assert.Empty(Run("fact_conflict", Listing(title: null, description: null, type: null, dealType: null)));
        Assert.Empty(Run("fact_conflict", Listing(title: "Apartment for sale", description: "Ready to move in.", type: null, dealType: null)));
    }

    // ---- DUPE-001

    [Fact]
    public void Dupe001_TheSameTitleAlone_IsNotEnough()
    {
        var a = Listing(title: "Apartment for sale in Batroun", location: "Batroun", price: 300_000, size: 150);
        var b = Listing(title: "Apartment for sale in Batroun", location: "Jounieh", price: 900_000, size: 90);
        Assert.Empty(NearDuplicates.Find([a, b], Verticals, new CheckOptions()));
    }

    [Fact]
    public void Dupe001_DifferentSourceIdsWithTheSameReference_AreACandidate_NoSurvivorChosen()
    {
        var a = Listing(@ref: "CD143144");
        var b = Listing(@ref: "CD143144", title: "Other title", location: "Beirut", size: 80, price: 100_000);
        var finding = Assert.Single(Run("duplicate_ref", a, b));
        Assert.Equal((FindingKind.Verify, (string?)null), (finding.Kind, finding.SuggestedValue));
        Assert.Equal([b.Id], finding.Evidence["listings"].Deserialize<List<Guid>>());
    }

    [Fact]
    public void Dupe001_SimilarUnitsThatShareOnlyAPhoto_AreNotGrouped()
    {
        // Reused project photography alone: one shared image never makes two listings the same item.
        var a = Listing(@ref: "AB1", price: 300_000, size: 100, location: "Batroun", photos: ["https://cdn.example/p/1.jpg", "https://cdn.example/p/a.jpg"]);
        var b = Listing(@ref: "AB2", price: 500_000, size: 140, location: "Jbeil", photos: ["https://cdn.example/p/1.jpg", "https://cdn.example/p/b.jpg"]);
        Assert.Empty(NearDuplicates.Find([a, b], Verticals, new CheckOptions()));
    }

    // ---- LOC-001

    [Fact]
    public void Loc001_OtherInBatroun_WithNoPreciseEvidence_AsksForTheArea_AndSuggestsNone()
    {
        var neighbour = Listing(location: "Kfaraabida, Batroun");
        var finding = Assert.Single(Run("vague_location", Listing(location: "Other in Batroun", description: "Near the old souks."), neighbour));
        Assert.Equal((FindingKind.Verify, (string?)null), (finding.Kind, finding.SuggestedValue));
    }

    [Fact]
    public void Loc001_AMappedAreaTheTextNames_IsACandidate_ButOnlyAsALocation_NotAsProximity()
    {
        var neighbour = Listing(location: "Kfaraabida, Batroun");
        var candidate = Assert.Single(Run("vague_location", Listing(location: "Other in Batroun", description: "Apartment in Kfaraabida with sea view."), neighbour));
        Assert.Equal((FindingKind.Likely, "Kfaraabida, Batroun"), (candidate.Kind, candidate.SuggestedValue));

        var near = Assert.Single(Run("vague_location", Listing(location: "Other in Batroun", description: "Apartment near Kfaraabida, 5 minutes from Kfaraabida."), neighbour));
        Assert.Equal((FindingKind.Verify, (string?)null), (near.Kind, near.SuggestedValue));
    }

    // ---- LANG-001

    [Fact]
    public void Lang001_EnglishApartment_ArabicTownhouse_IsAConflictWithBothPhrases()
    {
        var finding = Assert.Single(Run("language_mismatch", Listing(description: "A bright apartment with sea view.\n\nتاون هاوس مشمس مع إطلالة على البحر")));
        Assert.Equal((FindingKind.Verify, "type", "apartment", "townhouse"), (finding.Kind, finding.Params["aspect"], finding.Params["en"], finding.Params["ar"]));
        Assert.Equal(("apartment", "تاون هاوس"), (finding.Params["enQuote"], finding.Params["arQuote"]));
        Assert.Null(finding.SuggestedValue);
    }

    [Fact]
    public void Lang001_ADifferentDealOrCondition_IsAConflict()
    {
        var deal = Assert.Single(Run("language_mismatch", Listing(description: "Apartment for sale.\n\nشقة للإيجار في البترون")));
        Assert.Equal("purpose", deal.Params["aspect"]);
        var condition = Assert.Single(Run("language_mismatch", Listing(description: "Apartment under construction.\n\nشقة جاهزة للسكن")));
        Assert.Equal("condition", condition.Params["aspect"]);
    }

    [Fact]
    public void Lang001_ABedroomCountOneLanguageOmits_IsAGap_NotAContradiction()
    {
        Assert.Empty(Run("language_mismatch", Listing(description: "Apartment with 3 bedrooms.\n\nشقة جميلة في البترون")));
        var mismatch = Assert.Single(Run("language_mismatch", Listing(description: "Apartment with 3 bedrooms.\n\nشقة بـ 4 غرف نوم")));
        Assert.Equal(("bedrooms", "3 bedrooms"), (mismatch.Params["aspect"], mismatch.Params["enQuote"]));
    }

    [Fact]
    public void Lang001_DifferentMarketingAdjectivesWithMatchingFacts_RaiseNothing() =>
        Assert.Empty(Run("language_mismatch", Listing(description: "Stunning luxurious apartment for sale.\n\nشقة رائعة وفاخرة للبيع")));

    [Fact]
    public void Lang001_PaintHousesAgainstArabicTownhouses_IsAmbiguity_NeverSilentlyPenthouses()
    {
        var listing = Listing(title: "3 Paint houses in Batroun", description: "3 Paint houses with garden.\n\n3 تاون هاوس مع حديقة", type: null);
        Assert.Empty(Run("language_mismatch", listing));
        Assert.Contains(Run("text_wording", listing), d => d.Params["aspect"] == "paint_house");
        Assert.Empty(Run("known_typo", listing));
    }

    // ---- PRICE-001

    [Fact]
    public void Price001_AStartingFromStatementAndAFixedPriceForTheSameAmount_IsAReview_NeverAChange()
    {
        var finding = Assert.Single(Run("starting_price", Listing(description: "Starting from USD 350,000.", price: 350_000)));
        Assert.Equal((FindingKind.Verify, (string?)null, "350000"), (finding.Kind, finding.SuggestedValue, finding.CurrentValue));
    }

    [Fact]
    public void Price001_ManyUnitsWithNoStartingStatement_GetNoFromSuggestion() =>
        Assert.Empty(Run("starting_price", Listing(description: "Units of 90 to 160 m² are available, price USD 350,000.", price: 350_000)));

    [Fact]
    public void Price001_ATotalAndADeposit_AreNotConflictingPrices()
    {
        var listing = Listing(description: "USD 350,000 total, USD 35,000 deposit. Down payment starting from USD 35,000.", price: 350_000);
        Assert.Empty(Run("starting_price", listing));
        Assert.Empty(Run("price_vs_text", listing));
    }

    [Fact]
    public void Price001_AStartingFromAnotherFigure_OrAPricePerMetre_IsAnotherOffer()
    {
        Assert.Empty(Run("starting_price", Listing(description: "Other units starting from USD 250,000.", price: 350_000)));
        Assert.Empty(Run("starting_price", Listing(description: "Land starting from $2,000 per sqm.", price: 2_000)));
    }
}
