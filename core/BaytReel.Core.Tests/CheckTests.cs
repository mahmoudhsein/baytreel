using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BaytReel.Core.Checks;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Features.Checks;
using BaytReel.Core.Listings;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Tests.Infrastructure;
using BaytReel.Core.Verticals;
using BaytReel.Core.Verticals.RealEstate;
using BaytReel.Core.Verticals.RealEstate.Rules;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Core.Tests;

[Collection(ApiCollection.Name)]
public sealed class CheckTests(ApiFixture fixture)
{
    private readonly BaytReelApiFactory _factory = fixture.Factory;

    private static readonly DateTimeOffset Now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    private static readonly VerticalRegistry Verticals = new([new RealEstateVertical()]);

    private static Listing Apartment(
        string? @ref = "CD100001",
        string dealType = "sale",
        long? price = 300_000,
        long? size = 150,
        long? bedrooms = 3,
        string? title = "3-bedroom apartment for sale in Achrafieh",
        string location = "Achrafieh",
        string cover = "https://cdn.example/a/1.jpg",
        string? listedOn = null,
        long? floor = 4)
    {
        var attributes = new Dictionary<string, JsonElement> { ["property_type"] = JsonSerializer.SerializeToElement("apartment") };
        if (floor is { } f)
        {
            attributes["floor"] = JsonSerializer.SerializeToElement(f);
        }

        if (size is { } s)
        {
            attributes["size_sqm"] = JsonSerializer.SerializeToElement(s);
        }

        if (bedrooms is { } b)
        {
            attributes["bedrooms"] = JsonSerializer.SerializeToElement(b);
        }

        if (listedOn is not null)
        {
            attributes["listed_on"] = JsonSerializer.SerializeToElement(listedOn);
        }

        var id = Guid.NewGuid();
        return new Listing
        {
            Id = id,
            Vertical = RealEstateVertical.VerticalId,
            Ref = @ref,
            DealType = dealType,
            Category = "Apartment",
            Title = title,
            PriceAmount = price,
            PriceCurrency = "USD",
            Location = location,
            Attributes = attributes,
            ContentHash = "x",
            Photos = [new ListingPhoto { ListingId = id, Position = 0, SourceUrl = cover }],
        };
    }

    private static List<(string Code, FindingDraft Draft)> Run(IReadOnlyList<Listing> all, Listing target, CheckOptions? options = null)
    {
        var context = CheckRunner.BuildContext(all, Verticals, options ?? new CheckOptions(), Now);
        return RealEstateRules.All.SelectMany(r => r.Check(target, context).Select(d => (r.Code, d))).ToList();
    }

    private static List<(string Code, FindingDraft Draft)> Run(Listing listing) => Run([listing], listing);

    [Fact]
    public void CleanListing_HasNoFindings() => Assert.Empty(Run(Apartment()));

    [Fact]
    public void SaleAtRentPrice_IsConfirmed_WhenTheTitleSaysRent_OtherwiseLikely()
    {
        var proven = Assert.Single(Run(Apartment(price: 1_200, title: "Apartment for rent in Achrafieh")), f => f.Code == "deal_type_price").Draft;
        var suspected = Assert.Single(Run(Apartment(price: 1_200, size: null)), f => f.Code == "deal_type_price").Draft;
        var rentAtSalePrice = Assert.Single(Run(Apartment(dealType: "rent", price: 400_000, title: "Apartment for sale")), f => f.Code == "deal_type_price").Draft;

        Assert.Equal((FindingKind.Confirmed, "rent"), (proven.Kind, proven.SuggestedValue));
        Assert.Equal(FindingKind.Likely, suspected.Kind);
        Assert.Equal((FindingKind.Confirmed, "sale"), (rentAtSalePrice.Kind, rentAtSalePrice.SuggestedValue));
    }

    [Fact]
    public void PricePerSqm_NumbersAlone_OnlyAskAPersonToCheck()
    {
        var finding = Assert.Single(Run(Apartment(price: 2_000, size: 150)), f => f.Code == "price_per_sqm").Draft;
        Assert.Equal((FindingKind.Verify, "price_amount", null, "numbers"), (finding.Kind, finding.Field, finding.SuggestedValue, finding.Params["basis"]));
    }

    [Fact]
    public void MissingFields_AreConfirmed()
    {
        var listing = Apartment(size: null, bedrooms: null, floor: null);
        listing.Photos.Clear();

        // Another listing of the agency carries these fields, so the site has them.
        var fields = Run([listing, Apartment(@ref: "CD100002")], listing).Where(f => f.Code == "missing_field").Select(f => f.Draft).ToList();

        Assert.All(fields, f => Assert.Equal((FindingKind.Confirmed, FindingSeverity.Missing), (f.Kind, f.Severity)));
        Assert.Equal(["attributes.bedrooms", "attributes.floor", "attributes.size_sqm", "photos"], fields.Select(f => f.Field).Order());
        // No listing of the agency has them: its source doesn't carry those fields, so nothing is asked.
        Assert.DoesNotContain(Run(listing), f => f.Code == "missing_field");
    }

    [Fact]
    public void AWebsiteWithSearchFilters_IsAskedForWhatItsFiltersCover_EvenWhenNoListingHasIt()
    {
        var listing = Apartment(floor: null);
        var other = Apartment(@ref: "CD100002", floor: null);
        other.Attributes["parking_spaces"] = JsonSerializer.SerializeToElement(2);
        // The site's filters have Floor, Bedrooms, size and year built, not View or Parking; its reader reads no view or year.
        var site = new ListingSource
        {
            Name = "Website",
            Kind = ListingSourceKind.Website,
            Config = new()
            {
                ["searchFields"] = JsonSerializer.SerializeToElement(new[] { "bedrooms", "floor", "size_sqm", "year_built" }),
                ["attributes"] = JsonSerializer.SerializeToElement(new { bedrooms = new { selector = ".beds" }, floor = new { selector = ".row", label = "Floor" },
                    size_sqm = new { selector = ".size" }, parking_spaces = new { selector = ".row", label = "Parking Spaces" } }),
                ["fields"] = JsonSerializer.SerializeToElement(new { photos = new { selector = "img" } }),
            },
        };
        var bare = Apartment(@ref: "CD100003", floor: null, bedrooms: null, size: null);
        bare.Photos.Clear();
        var context = CheckRunner.BuildContext([listing, other, bare], Verticals, new CheckOptions(), Now, [site]);

        var asked = new MissingFieldsRule().Check(bare, context).Select(d => d.Field).Order().ToList();

        // Floor although no listing has one; parking because a listing shows it; not year_built (a filter the reader
        // can't read) nor view (neither a filter nor on any listing).
        Assert.Equal(["attributes.bedrooms", "attributes.floor", "attributes.size_sqm", "photos"], asked);
        Assert.True(context.Carries("attributes.floor"));
        Assert.True(context.Carries("attributes.parking_spaces"));
        Assert.False(context.Carries("attributes.view"));
        Assert.False(context.Carries("attributes.year_built"));
    }

    [Fact]
    public void MissingFields_UseTheListingsOwnMappedSource_NotOtherSourcesOrFreeText()
    {
        var site = new ListingSource
        {
            Id = Guid.NewGuid(), Name = "Website", Kind = ListingSourceKind.Website,
            Config = new()
            {
                ["fields"] = JsonSerializer.SerializeToElement(new { category = new { selector = ".category" }, description = new { selector = ".description" } }),
                ["attributes"] = JsonSerializer.SerializeToElement(new
                {
                    floor = new { selector = ".floor" },
                    view = new { selector = ".description", pattern = "Sea view" },
                }),
            },
        };
        var api = new ListingSource
        {
            Id = Guid.NewGuid(), Name = "API", Kind = ListingSourceKind.Api,
            Config = new()
            {
                ["attributes"] = JsonSerializer.SerializeToElement(new { view = new { path = "View" }, parking_spaces = new { path = "Parking" } }),
            },
        };
        var target = Apartment(floor: null, price: null);
        target.Description = "Sea view, on the 5th floor, 2 parking spaces.";
        var other = Apartment();
        other.Attributes["view"] = JsonSerializer.SerializeToElement("Sea view");
        other.Attributes["parking_spaces"] = JsonSerializer.SerializeToElement(2);
        var links = new[]
        {
            new SourceListing { ListingId = target.Id, SourceId = site.Id, ExternalId = "A", LastSeenAt = Now },
            new SourceListing { ListingId = other.Id, SourceId = api.Id, ExternalId = "B", LastSeenAt = Now },
        };

        var context = CheckRunner.BuildContext([target, other], Verticals, new CheckOptions(), Now, [site, api], links: links);
        Assert.True(context.Carries(target, "attributes.floor")); // supported even though the field is empty
        Assert.False(context.Carries(target, "attributes.view")); // text extraction is not a structured field
        Assert.False(context.Carries(target, "attributes.parking_spaces")); // only the other source supports it
        Assert.True(context.Carries(other, "attributes.view"));
        Assert.False(context.Carries(target, "price_amount")); // no mapped price field
        Assert.Equal("attributes.floor", Assert.Single(new MissingFieldsRule().Check(target, context)).Field);
        Assert.Empty(new DetailsOnlyInTextRule().Check(target, context));
    }

    [Fact]
    public void UnmappedFiles_LearnOnlyFromTheirOwnListings()
    {
        var sourceA = new ListingSource { Id = Guid.NewGuid(), Name = "File A", Kind = ListingSourceKind.File };
        var sourceB = new ListingSource { Id = Guid.NewGuid(), Name = "File B", Kind = ListingSourceKind.File };
        var target = Apartment();
        var sameFile = Apartment();
        sameFile.Attributes["view"] = JsonSerializer.SerializeToElement("Sea view");
        var otherFile = Apartment();
        otherFile.Attributes["parking_spaces"] = JsonSerializer.SerializeToElement(2);
        var links = new[]
        {
            new SourceListing { ListingId = target.Id, SourceId = sourceA.Id, ExternalId = "A" },
            new SourceListing { ListingId = sameFile.Id, SourceId = sourceA.Id, ExternalId = "B" },
            new SourceListing { ListingId = otherFile.Id, SourceId = sourceB.Id, ExternalId = "C" },
        };
        var catalog = FieldsInUse.ForListings([target, sameFile, otherFile], [sourceA, sourceB], links);
        Assert.Contains("attributes.view", catalog[target.Id]);
        Assert.DoesNotContain("attributes.parking_spaces", catalog[target.Id]);
        Assert.DoesNotContain("attributes.view", catalog[otherFile.Id]);
    }

    [Theory]
    [InlineData("commercial", "Office for rent", "Office for rent", false)]
    [InlineData("commercial", "Shop for rent", "Shop for rent", false)]
    [InlineData("commercial", "Warehouse for rent", "Warehouse for rent", false)]
    [InlineData("apartment", "House for sale", "Apartment for sale", false)]
    [InlineData("apartment", "بيت للبيع", "Apartment for sale", false)]
    [InlineData("apartment", "Detached house for sale", "Apartment for sale", true)]
    [InlineData("apartment", "Villa for sale", "Apartment for sale", true)]
    [InlineData("office", "Shop for rent", "Shop for rent", true)]
    [InlineData("house", "Apartment for sale", "Apartment for sale", true)]
    public void TypeInTitle_RespectsBroadCategoriesAndGenericHomeWording(string type, string title, string description, bool conflict)
    {
        var listing = Apartment(title: title);
        listing.Attributes["property_type"] = JsonSerializer.SerializeToElement(type);
        listing.Description = description;
        var context = CheckRunner.BuildContext([listing], Verticals, new CheckOptions(), Now);
        Assert.Equal(conflict, new TypeVsTitleRule().Check(listing, context).Any());
    }

    [Theory]
    [InlineData("House for sale", "Apartment for sale", false)]
    [InlineData("بيت للبيع", "Apartment for sale", false)]
    [InlineData("Apartment for sale", "بيت للبيع", false)]
    [InlineData("Detached house for sale", "Apartment for sale", true)]
    [InlineData("Villa for sale", "Apartment for sale", true)]
    [InlineData("Office for sale", "Shop for sale", true)]
    public void TypeInDescription_RespectsGenericHomeWordingButKeepsRealConflicts(string title, string description, bool conflict)
    {
        var listing = Apartment(title: title);
        listing.Description = description;
        var context = CheckRunner.BuildContext([listing], Verticals, new CheckOptions(), Now);
        Assert.Equal(conflict, new FactConflictRule().Check(listing, context).Any(f => f.Field == "attributes.property_type"));
    }

    [Fact]
    public void TypeInTitle_NamesOneTypeOnly()
    {
        Assert.Equal("warehouse", Re.TypeInTitle("Warehouse for rent in Dekwaneh"));
        Assert.Null(Re.TypeInTitle("Shop with apartment above"));
        Assert.Null(Re.TypeInTitle("Prime location for rent"));
        Assert.Null(Re.TypeInTitle("Commercial space for rent"));
    }

    [Fact]
    public void AMissingFloor_IsAskedOnlyWhereThereIsOne_AndTakenFromTheDescriptionWhenStated()
    {
        var stated = Apartment(floor: null);
        stated.Description = "Spacious apartment on the 3rd floor with a sea view.";
        var land = Apartment(floor: null, bedrooms: null);
        land.Attributes["property_type"] = JsonSerializer.SerializeToElement("land");
        land.Attributes["land_sqm"] = JsonSerializer.SerializeToElement(900);
        var villa = Apartment(floor: null);
        villa.Attributes["property_type"] = JsonSerializer.SerializeToElement("villa");

        var floor = Assert.Single(Run([stated, Apartment(@ref: "CD100002")], stated), f => f.Draft.Field == "attributes.floor").Draft;

        Assert.Equal((FindingKind.Likely, "3"), (floor.Kind, floor.SuggestedValue));
        Assert.DoesNotContain(Run(land), f => f.Draft.Field == "attributes.floor");
        Assert.DoesNotContain(Run(villa), f => f.Draft.Field == "attributes.floor");
        Assert.Equal("0", MissingFieldsRule.FloorIn("Shop on the ground floor"));
        Assert.Equal("5", MissingFieldsRule.FloorIn("شقة في الطابق 5"));
        Assert.Null(MissingFieldsRule.FloorIn("Building of 8 floors, apartments on the 2nd floor and 6th floor"));
    }

    [Theory]
    [InlineData("commercial", "Commercial", "Office for sale")]
    [InlineData("shop", "Commercial", "Prime location shop for sale")]
    [InlineData("land", "Land", "Land for sale")]
    [InlineData(null, "Commercial", "Office for sale")]
    [InlineData(null, "Commercial", "Prime location shop for sale")]
    public void MissingFloor_IsNotAskedForCommercialShopsOrLand(string? type, string category, string title)
    {
        var listing = Apartment(floor: null, title: title);
        listing.Category = category;
        listing.Attributes.Remove("property_type");
        if (type is not null)
        {
            listing.Attributes["property_type"] = JsonSerializer.SerializeToElement(type);
        }

        listing.Description = "On the 3rd floor.";
        var supported = new HashSet<string> { "attributes.floor" };
        Assert.False(MissingInformation.CanReport(listing, "attributes.floor", new RealEstateVertical(), supported));
        var context = CheckRunner.BuildContext([listing, Apartment(@ref: "CD100002")], Verticals, new CheckOptions(), Now);
        Assert.DoesNotContain(new MissingFieldsRule().Check(listing, context), f => f.Field == "attributes.floor");
    }

    [Theory]
    [InlineData("penthouse", "Penthouse for sale", "Panoramic sea view.", null)]
    [InlineData("apartment", "Penthouse for sale", "Panoramic sea view.", null)]
    [InlineData("penthouse", "Penthouse for sale", "Located on the top floor.", null)]
    [InlineData("penthouse", "Penthouse for sale", "Parking on the 2nd floor.", null)]
    [InlineData("penthouse", "Penthouse for sale", "On the 7th floor.", "7")]
    [InlineData("penthouse", "Penthouse on the 7th floor", "Panoramic sea view.", "7")]
    [InlineData("penthouse", "Penthouse on the 7th floor", "On the 8th floor.", null)]
    [InlineData("apartment", "Apartment for sale", "Panoramic sea view.", "")]
    [InlineData("office", "Office for sale", "Panoramic sea view.", "")]
    public void MissingFloor_PenthouseNeedsExplicitFloorEvidence_OrdinaryUnitsStillRequireIt(
        string type, string title, string description, string? expectedFloor)
    {
        var listing = Apartment(floor: null, title: title);
        listing.Attributes["property_type"] = JsonSerializer.SerializeToElement(type);
        listing.Category = type;
        listing.Description = description;
        var supported = new HashSet<string> { "attributes.floor" };
        Assert.Equal(expectedFloor is not null, MissingInformation.CanReport(listing, "attributes.floor", new RealEstateVertical(), supported));
        var context = CheckRunner.BuildContext([listing, Apartment(@ref: "CD100002")], Verticals, new CheckOptions(), Now);
        var findings = new MissingFieldsRule().Check(listing, context).Where(f => f.Field == "attributes.floor").ToList();
        if (expectedFloor is null)
        {
            Assert.Empty(findings);
        }
        else
        {
            Assert.Equal(expectedFloor == "" ? null : expectedFloor, Assert.Single(findings).SuggestedValue);
        }
    }

    [Fact]
    public void AFloorFromTheDescription_IsTheUnits_NotTheParkingsOrTheBuildings()
    {
        // Cases from live listings (December 2026 audit).
        Assert.Null(MissingFieldsRule.FloorIn("New project in Batroun.\nParking Spots in the basement and ground floor\nمواقف سيارات في الطابق السفلي والطابق الأرضي"));
        Assert.Null(MissingFieldsRule.FloorIn("Located on a high floor, one apartment per floor."));
        Assert.Equal("1", MissingFieldsRule.FloorIn(
            "This spacious 200 sqm 1st-floor apartment offers privacy with only 1 apartment per floor.\nThis beautiful apartment on first floor consists of:"));
        Assert.Equal("1", MissingFieldsRule.FloorIn("تتكون هذه الشقة الجميلة في الطابق الأول من:"));
        Assert.Equal("3", MissingFieldsRule.FloorIn("An office located on the 3rd Floor"));
        Assert.Equal("0", MissingFieldsRule.FloorIn("Ground floor apartment with a garden"));
    }

    [Theory]
    [InlineData("This spacious 200 sqm 1st-floor apartment offers privacy with only 1 apartment per floor.", "1")]
    [InlineData("Apartment on the 5th floor (not last floor), 2 parking spaces.", "5")]
    [InlineData("Ground-Floor Home with a private terrace", "0")]
    [InlineData("شقة رائعة في الطابق الأرضي", "0")]
    [InlineData("يقع في الطابق -١.", "-1")]
    [InlineData("Heating system installed - floor -2 Price 330,000$", "-2")]
    [InlineData("Fully decorated, 3nd Floor", "3")]
    [InlineData("Apartment on 9th Floor with 2 apartments per floor.", "9")]
    [InlineData("Apartment on 5th floor. 1 parking spot on the 2nd floor.", "5")]
    [InlineData("Parking on the 2nd floor and storage on the ground floor.", null)]
    [InlineData("Second floor apartment. Features: 3rd floors.", null)]
    [InlineData("Duplex with views from the 10th and 11th floors.", null)]
    public void FloorExtraction_ReadsOnlyTheUnitsActualFloor(string description, string? expected)
    {
        Assert.Equal(expected, MissingFieldsRule.FloorIn(description));
    }

    [Theory]
    [InlineData("apartment", "Apartment with 2 apartments per floor", "Located on 5th floor.", "5")]
    [InlineData("apartment", "Under construction apartment", "Starting $140,000. Modern building with 10 floors, 100 sqm apartments.", null)]
    [InlineData("apartment", "Under construction project", "Starting price $246,000, offering 112 sqm apartments.", null)]
    [InlineData("apartment", "Under construction project", "Pick the apartment, floor, layout and terrace.", null)]
    [InlineData("apartment", "Two adjacent apartments", "Each apartment has a separate deed.", null)]
    [InlineData("duplex", "Penthouse duplex", "Panoramic view", null)]
    [InlineData("duplex", "Duplex apartment", "First floor: salon. Second floor: bedrooms.", null)]
    [InlineData("apartment", "Duplex apartment", "The second floor offers 150 sqm of open space.", null)]
    [InlineData("apartment", "Exclusive apartment for sale", "This brand-new duplex offers spacious interiors. The second floor offers 150 sqm of open space.", null)]
    [InlineData("duplex", "Duplex apartment", "Located on the 7th floor of a building.", "7")]
    [InlineData("duplex", "Duplex apartment", "Panoramic view.", "")]
    public void FloorMissing_OnlySingleUnitBuildingFloors(string type, string title, string description, string? expected)
    {
        var listing = Apartment(floor: null, title: title);
        listing.Attributes["property_type"] = JsonSerializer.SerializeToElement(type);
        listing.Category = type;
        listing.Description = description;
        var supported = new HashSet<string> { "attributes.floor" };
        var context = CheckRunner.BuildContext([listing, Apartment(@ref: "CD100002")], Verticals, new CheckOptions(), Now);
        var drafts = new MissingFieldsRule().Check(listing, context).Where(d => d.Field == "attributes.floor").ToList();
        Assert.Equal(expected is not null, MissingInformation.CanReport(listing, "attributes.floor", new RealEstateVertical(), supported));
        if (expected is null)
        {
            Assert.Empty(drafts);
        }
        else
        {
            Assert.Equal(expected == "" ? null : expected, Assert.Single(drafts).SuggestedValue);
        }
    }

    [Fact]
    public void CommercialDuplex_DoesNotNeedBedroomsOrFloor_ButItsStatedSizeIsSuggested()
    {
        var listing = Apartment(floor: null, bedrooms: null, size: null, title: "Duplex Office for rent");
        listing.Category = "Commercial";
        listing.Attributes["property_type"] = JsonSerializer.SerializeToElement("duplex");
        listing.Description = "New Duplex Office for Rent 250 sqm. Total m2: 250 m2. Divided into 125 m2 on each level.";
        var context = CheckRunner.BuildContext([listing, Apartment(@ref: "CD100002")], Verticals, new CheckOptions(), Now);
        var draft = Assert.Single(new MissingFieldsRule().Check(listing, context));
        Assert.Equal(("attributes.size_sqm", "250"), (draft.Field, draft.SuggestedValue));
        Assert.False(MissingInformation.CanReport(listing, "attributes.bedrooms", new RealEstateVertical(),
            new HashSet<string> { "attributes.bedrooms" }));
    }

    [Theory]
    [InlineData("Almost furnished. شبه مفروشة", "semi_furnished")]
    [InlineData("Fully furnished. مفروشة بالكامل", "furnished")]
    [InlineData("Unfurnished office. غير مفروشة", "unfurnished")]
    [InlineData("The apartment can be rented furnished or unfurnished.", null)]
    [InlineData("Also available fully furnished and equipped.", null)]
    [InlineData("High-end furnishing and modern decor", null)]
    public void FurnishingEvidence_RecognizesQualifiersAndOptionalChoices(string description, string? expected)
    {
        Assert.Equal(expected, DetailsOnlyInTextRule.Furnishing(description)?.Value);
    }

    [Theory]
    [InlineData("2 underground parking spaces and additional visitor parking", "2")]
    [InlineData("1 covered parking, 6 visitor parking spots", "1")]
    [InlineData("2 Underground Parking Spots. 2 parking spots.", "2")]
    [InlineData("Parking for 3 cars.", "3")]
    [InlineData("Underground Parking Fits 2 Cars", "2")]
    [InlineData("parking 1", "1")]
    [InlineData("12 dedicated parking spaces", "12")]
    [InlineData("2 Parking Spots underground 2 parkings facing", null)]
    [InlineData("A private parking space. Features: 4 parking.", null)]
    [InlineData("6 visitor parking spots", null)]
    public void ParkingEvidence_RecognizesAssignedSpacesAndRejectsAmbiguousTotals(string description, string? expected)
    {
        Assert.Equal(expected, DetailsOnlyInTextRule.ParkingIn(description)?.Value);
    }

    [Fact]
    public void TitleHabitsMostOfTheAgencysTitlesShare_AreItsHouseStyle_NotAFinding()
    {
        // Like the pilot site: slashes and the REF in nearly every title; one title also shouts.
        var listings = Enumerable.Range(0, 12).Select(i =>
            Apartment(@ref: $"CD6{i:00000}", title: $"Sea view/prime location/Easy access/Batroun/البترون/REF#CD6{i:00000}", cover: $"https://cdn.example/s{i}.jpg")).ToList();
        var loud = Apartment(@ref: "CD699999", title: "LUXURIOUS APARTMENT/SEA VIEW/BATROUN/REF#CD699999", cover: "https://cdn.example/loud.jpg");
        listings.Add(loud);

        Assert.DoesNotContain(Run(listings, listings[0]), f => f.Code == "title_format");
        Assert.Equal("all_caps", Assert.Single(Run(listings, loud), f => f.Code == "title_format").Draft.Params["problems"]);
        // A word written twice in a row is a slip; a word used twice in a title isn't.
        Assert.Contains("repeated_words", TitleFormatRule.Problems("Apartment for for sale in Achrafieh"));
        Assert.DoesNotContain("repeated_words", TitleFormatRule.Problems("200 SQM Apartment for sale/One Apartment per floor"));
    }

    [Fact]
    public void AnUpmarketPrice_IsNotAnOutlier_ButATypoSizedOneIs()
    {
        var group = Enumerable.Range(0, 10).Select(i => Apartment(@ref: $"CD7{i:00000}", price: 600_000 + i * 20_000, cover: $"https://cdn.example/o{i}.jpg")).ToList();
        var upmarket = Apartment(@ref: "CD799998", price: 1_500_000, cover: "https://cdn.example/up.jpg");
        var extraZero = Apartment(@ref: "CD799999", price: 6_500_000, cover: "https://cdn.example/zero.jpg");
        group.AddRange([upmarket, extraZero]);

        Assert.DoesNotContain(Run(group, upmarket), f => f.Code == "price_outlier");
        Assert.Single(Run(group, extraZero), f => f.Code == "price_outlier");
    }

    [Fact]
    public void PrimeLocation_DoesNotProveARental()
    {
        var finding = Assert.Single(Run(Apartment(price: 5_000, title: "Sea view/Prime location/Achrafieh")), f => f.Code == "deal_type_price").Draft;
        Assert.Equal(FindingKind.Likely, finding.Kind);
        Assert.Equal(FindingKind.Confirmed, Assert.Single(Run(Apartment(price: 1_200, title: "Appartement en location à Achrafieh")), f => f.Code == "deal_type_price").Draft.Kind);
    }

    [Fact]
    public void KeywordTitle_GetsAFactBasedSuggestion_AndARefMismatchIsConfirmed()
    {
        var keywords = Assert.Single(Run(Apartment(title: "APARTMENT / SALE / ACHRAFIEH / SEA VIEW")), f => f.Code == "title_format").Draft;
        var mismatch = Run(Apartment(title: "Apartment for sale REF #CD999999"));

        Assert.Equal("3-bedroom apartment for sale in Achrafieh, 150 m²", keywords.SuggestedValue);
        Assert.Contains("keyword_list", keywords.Params["problems"]);
        Assert.Equal(FindingKind.Confirmed, Assert.Single(mismatch, f => f.Code == "ref_mismatch").Draft.Kind);
    }

    [Fact]
    public void AWebsiteListingWithoutADealType_StillGetsATitleSuggestion()
    {
        var listing = Apartment(title: "Huge Lounge/living spaces/under construction/Batroun/البترون/REF#CD143145");
        listing.DealType = null;
        listing.Location = "Batroun Town, Batroun";
        var forSale = Apartment(title: "Duplex for sale/Calm Neighborhood/Panoramic view/REF#FS143094");
        forSale.DealType = null;
        var shop = Apartment(title: "GROUND FLOOR SHOP/HIGH CEILING/PRIME LOCATION/REF#TO143084");
        (shop.DealType, shop.Category, shop.Attributes) = (null, "Commercial", new() { ["size_sqm"] = JsonSerializer.SerializeToElement(120) });

        static string? Suggested(Listing l) => Assert.Single(Run(l), f => f.Code == "title_format").Draft.SuggestedValue;

        // A title with Arabic in it is never rewritten away from it (spec TITLE-001): a person looks, nothing is suggested.
        Assert.Null(Suggested(listing));
        Assert.Equal("3-bedroom apartment for sale in Achrafieh, 150 m²", Suggested(forSale));
        Assert.Equal("Shop in Achrafieh, 120 m²", Suggested(shop));
    }

    [Fact]
    public void DuplicateRefs_AndSharedCovers_ComeFromTheWholeAgency()
    {
        const string shared = "https://cdn.example/templates/cover.jpg";
        var a = Apartment(cover: shared);
        var b = Apartment(cover: shared);
        var others = Enumerable.Range(0, 3).Select(i => Apartment(@ref: $"CD20000{i}", cover: shared)).ToList();
        List<Listing> all = [a, b, .. others];

        var findings = Run(all, a);

        var duplicate = Assert.Single(findings, f => f.Code == "duplicate_ref").Draft;
        Assert.Equal([b.Id], duplicate.Evidence["listings"].Deserialize<List<Guid>>());
        var cover = Assert.Single(findings, f => f.Code == "shared_cover_photo").Draft;
        Assert.Equal("5", cover.Params["count"]);
        Assert.Equal((FindingKind.Verify, (string?)null), (cover.Kind, cover.SuggestedValue));
    }

    [Theory]
    [InlineData("https://cdn.example/listings/{0}/1.jpg")]
    [InlineData("https://cdn{0}.example/1.jpg")]
    [InlineData("https://cdn.example/photo.jpg?id={0}")]
    [InlineData("https://cdn.example/1_{0}.jpg")]
    public void DifferentImageAddressesWithSimilarNames_AreNotSharedCovers(string address)
    {
        var listings = Enumerable.Range(1, 6).Select(i => Apartment(@ref: $"CD{i:000000}",
            cover: string.Format(System.Globalization.CultureInfo.InvariantCulture, address, i))).ToList();
        Assert.All(listings, listing => Assert.DoesNotContain(Run(listings, listing), f => f.Code == "shared_cover_photo"));
    }

    [Fact]
    public void PriceOutlier_IsLikely_AgainstItsGroup()
    {
        var group = Enumerable.Range(0, 10).Select(i => Apartment(@ref: $"CD3{i:00000}", price: 300_000 + i * 3_000, cover: $"https://cdn.example/{i}.jpg")).ToList();
        var outlier = Apartment(@ref: "CD399999", price: 1_500_000, cover: "https://cdn.example/x.jpg");
        group.Add(outlier);

        var finding = Assert.Single(Run(group, outlier), f => f.Code == "price_outlier").Draft;

        Assert.Equal((FindingKind.Likely, "high"), (finding.Kind, finding.Params["direction"]));
        Assert.DoesNotContain(Run(group, group[0]), f => f.Code == "price_outlier");
    }

    [Fact]
    public void InstalmentPrice_NeedsTheTextAndALowPrice()
    {
        var group = Enumerable.Range(0, 10).Select(i => Apartment(@ref: $"CD4{i:00000}", size: null, cover: $"https://cdn.example/{i}.jpg")).ToList();
        var instalment = Apartment(@ref: "CD499999", price: 40_000, size: null, title: "Apartment for sale, 40,000 down payment and instalments");
        group.Add(instalment);

        Assert.Single(Run(group, instalment), f => f.Code == "instalment_price");
    }

    [Fact]
    public void OldListing_AsksToVerify_WithoutASuggestion()
    {
        var finding = Assert.Single(Run(Apartment(listedOn: "01/01/2025")), f => f.Code == "possibly_outdated").Draft;
        Assert.Equal((FindingKind.Verify, null), (finding.Kind, finding.SuggestedValue));
        Assert.DoesNotContain(Run(Apartment(listedOn: "01/10/2026")), f => f.Code == "possibly_outdated");
    }

    [Fact]
    public void HowOldAListingMayGet_IsTheAgencysSetting_AndZeroTurnsTheCheckOff()
    {
        // Listed 4 months before Now (2026-11-30).
        var listing = Apartment(listedOn: "15/07/2026");

        List<string> Codes(int months) => RealEstateRules.All
            .SelectMany(r => r.Check(listing, CheckRunner.BuildContext([listing], Verticals, new CheckOptions(), Now, outdatedAfterMonths: months)).Select(_ => r.Code)).ToList();

        Assert.DoesNotContain("possibly_outdated", Codes(6));
        Assert.Contains("possibly_outdated", Codes(3));
        Assert.DoesNotContain("possibly_outdated", Codes(0));
    }

    [Fact]
    public void NearDuplicates_GroupTheSameItem_ByFactsPhotosOrText_AndNeverAcrossDisagreeingFacts()
    {
        // The same flat listed twice with a new REF and a rounded price and size.
        var a = Apartment(@ref: "CD500001", price: 300_000, size: 150, cover: "https://cdn.example/a.jpg");
        var b = Apartment(@ref: "CD500002", price: 295_000, size: 148, cover: "https://cdn.example/b.jpg");
        // Same price and size but another floor: a different unit in the building.
        var otherFloor = Apartment(@ref: "CD500003", price: 300_000, size: 150, floor: 7, cover: "https://cdn.example/c.jpg");
        // Two photos in common, though its listed price moved more than the tolerance.
        var c = Apartment(@ref: "CD500004", price: 500_000, size: null, bedrooms: null, floor: null, location: "Beirut", cover: "https://cdn.example/p/1.jpg");
        var d = Apartment(@ref: "CD500005", price: 380_000, size: null, bedrooms: null, floor: null, location: "Achrafieh, Beirut", cover: "https://cdn.example/p/1.jpg?w=800");
        c.Photos.Add(new ListingPhoto { ListingId = c.Id, Position = 1, SourceUrl = "https://cdn.example/p/2.jpg" });
        d.Photos.Add(new ListingPhoto { ListingId = d.Id, Position = 1, SourceUrl = "https://cdn.example/p/2.jpg" });
        // The same description, in other words of case and punctuation; one is a rent, so it stays apart.
        const string text = "Bright apartment with an open sea view, three bedrooms, two parking spaces and a large terrace on a quiet street.";
        var e = Apartment(@ref: "CD500006", price: 900_000, size: null, location: "Jounieh", cover: "https://cdn.example/e.jpg");
        var f = Apartment(@ref: "CD500007", price: 1_000_000, size: null, location: "Kaslik", cover: "https://cdn.example/f.jpg");
        var rent = Apartment(@ref: "CD500008", dealType: "rent", price: 2_000, size: null, location: "Jounieh", cover: "https://cdn.example/g.jpg");
        e.Description = text;
        f.Description = text.ToUpperInvariant().Replace(",", " -");
        rent.Description = text;
        List<Listing> all = [a, b, otherFloor, c, d, e, f, rent];

        var groups = NearDuplicates.Find(all, Verticals, new CheckOptions());

        Assert.Equal(new[] { a.Id, b.Id }.Order(), groups[a.Id].ListingIds);
        Assert.Equal(["facts"], groups[a.Id].Reasons);
        Assert.False(groups.ContainsKey(otherFloor.Id));
        Assert.Equal(new[] { c.Id, d.Id }.Order(), groups[c.Id].ListingIds);
        Assert.Equal(["photos"], groups[c.Id].Reasons);
        Assert.Equal(new[] { e.Id, f.Id }.Order(), groups[e.Id].ListingIds);
        Assert.Equal(["text"], groups[e.Id].Reasons);
        Assert.False(groups.ContainsKey(rent.Id));

        var finding = Assert.Single(Run(all, a), x => x.Code == NearDuplicateRule.RuleCode).Draft;
        Assert.Equal((FindingKind.Likely, null, groups[a.Id].Key), (finding.Kind, finding.Field, finding.Params["group"]));
        Assert.Equal([b.Id], finding.Evidence["listings"].Deserialize<List<Guid>>());
    }

    [Fact]
    public void LookAlikeUnits_WrittenUpInTheirOwnWords_AreNotDuplicates()
    {
        // Two 2-bedroom flats for 1,000 a month in Achrafieh, 126 and 120 m², from the same agent (live listings).
        const string stock = "\nAchrafieh is a desirable location and most vibrant city in Beirut.\nPlease do not hesitate to contact us for similar units.";
        var a = Apartment(@ref: "PF646", dealType: "rent", price: 1_000, size: 126, bedrooms: 2, floor: null, cover: "https://cdn.example/646.jpg");
        a.Description = "Cozy Furnished Apartment in a beautiful Building and Quiet Area with a Balcony and a Great Location! ABC Mall and Sassine Square are 3 minutes walking distance away! This 126 Sqm Apartment consists of 2 Bedrooms, 2 Bathrooms, Built-In Wardrobes, Generator, Security, 1 Parking and a Concierge." + stock;
        var b = Apartment(@ref: "PF936", dealType: "rent", price: 1_000, size: 120, bedrooms: 2, floor: null, cover: "https://cdn.example/936.jpg");
        b.Description = "Charming And Cozy Fully Furnished Apartment in a Modern Building And Quiet Area. This Cozy Apartment Has 2 Balconies with Greenery View. This 120 Sqm Apartment Is Furnished from A to Z, Consists of 2 Bedrooms, 2 Bathrooms, Living Room, Dining Room." + stock;
        // The same flat posted again: its text kept.
        var again = Apartment(@ref: "PF999", dealType: "rent", price: 1_000, size: 126, bedrooms: 2, floor: null, cover: "https://cdn.example/999.jpg");
        again.Description = a.Description.Replace("Great Location!", "great location.");
        var third = Apartment(@ref: "PF500", dealType: "rent", price: 3_000, size: 300, location: "Achrafieh", cover: "https://cdn.example/500.jpg");
        third.Description = "Huge flat." + stock;

        var groups = NearDuplicates.Find([a, b, again, third], Verticals, new CheckOptions());

        Assert.Equal(new[] { a.Id, again.Id }.Order(), groups[a.Id].ListingIds);
        Assert.False(groups.ContainsKey(b.Id));
    }

    [Fact]
    public void NearDuplicates_SkipSameRefs_TemplatePhotos_AndLargeGroups()
    {
        // Same REF is the duplicate REF check's job.
        var sameRef = new[] { Apartment(), Apartment() };
        // Two photos shared by many listings are the agency's logo and banner, not the property.
        var template = Enumerable.Range(0, 6).Select(i =>
        {
            var l = Apartment(@ref: $"CD6{i:00000}", price: 100_000 * (i + 1), size: null, location: $"Town {i}", cover: "https://cdn.example/logo.png");
            l.Photos.Add(new ListingPhoto { ListingId = l.Id, Position = 1, SourceUrl = "https://cdn.example/banner.png" });
            return l;
        });
        // Twelve identical units of a project are a pattern, not duplicates.
        var project = Enumerable.Range(0, 12).Select(i => Apartment(@ref: $"CD7{i:00000}", location: "Dbayeh", cover: $"https://cdn.example/u{i}.jpg"));

        Assert.Empty(NearDuplicates.Find([.. sameRef, .. template, .. project], Verticals, new CheckOptions()));
    }

    private async Task<(AsyncServiceScope Scope, CoreDbContext Db, CheckRunner Runner)> ForAgencyAsync(Guid agencyId)
    {
        var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agencyId);
        return (scope, scope.ServiceProvider.GetRequiredService<CoreDbContext>(), scope.ServiceProvider.GetRequiredService<CheckRunner>());
    }

    private async Task<CheckRunResult> CheckAsync(Guid agencyId, Func<CoreDbContext, Task>? change = null)
    {
        var (scope, db, runner) = await ForAgencyAsync(agencyId);
        await using var _ = scope;
        if (change is not null)
        {
            await change(db);
            await db.SaveChangesAsync();
        }

        return await runner.RunAsync(default);
    }

    private async Task<List<Finding>> FindingsAsync(Guid agencyId)
    {
        var (scope, db, _) = await ForAgencyAsync(agencyId);
        await using var __ = scope;
        return await db.Findings.AsNoTracking().ToListAsync();
    }

    [Fact]
    public async Task Runs_KeepTheSameFinding_ResolveFixedOnes_AndNeverReRaiseRejected()
    {
        var agency = await _factory.CreateAgencyAsync();
        var duplicateA = Apartment(@ref: "CD500001");
        var duplicateB = Apartment(@ref: "CD500001", cover: "https://cdn.example/b.jpg");
        var noSize = Apartment(@ref: "CD500002", size: null, cover: "https://cdn.example/c.jpg");

        var first = await CheckAsync(agency.Id, db =>
        {
            db.Listings.AddRange(duplicateA, duplicateB, noSize);
            return Task.CompletedTask;
        });
        Assert.Equal((3, 3, 0, 0), (first.Checked, first.Raised, first.Kept, first.Resolved));

        // Nothing changed: the same three findings stay open.
        var second = await CheckAsync(agency.Id);
        Assert.Equal((0, 3, 0), (second.Raised, second.Kept, second.Resolved));

        // The size is added and a reviewer rejects one duplicate finding.
        var third = await CheckAsync(agency.Id, async db =>
        {
            var listing = await db.Listings.SingleAsync(l => l.Id == noSize.Id);
            listing.Attributes = new(listing.Attributes) { ["size_sqm"] = JsonSerializer.SerializeToElement(120) };
            var rejected = await db.Findings.SingleAsync(f => f.ListingId == duplicateA.Id);
            rejected.Status = FindingStatus.Rejected;
        });
        Assert.Equal((0, 1, 1), (third.Raised, third.Kept, third.Resolved));

        var findings = await FindingsAsync(agency.Id);
        Assert.Equal(FindingStatus.Resolved, findings.Single(f => f.ListingId == noSize.Id).Status);
        Assert.Equal(FindingStatus.Rejected, findings.Single(f => f.ListingId == duplicateA.Id).Status);
        Assert.Equal(FindingStatus.Open, findings.Single(f => f.ListingId == duplicateB.Id).Status);

        // Listings are never changed by a check.
        var (scope, db, _) = await ForAgencyAsync(agency.Id);
        await using var __ = scope;
        Assert.Equal(2, await db.Listings.CountAsync(l => l.Ref == "CD500001" && l.Status == ListingStatus.Active));
        Assert.Empty(await db.ListingVersions.ToListAsync());
    }

    [Fact]
    public async Task RetiredSizeFormat_ResolvesOpenFindingsWithoutChangingOldDecisionsOrListings()
    {
        var agency = await _factory.CreateAgencyAsync();
        var listing = Apartment(title: "150 sqm apartment for sale in Achrafieh");
        var statuses = new[] { FindingStatus.Open, FindingStatus.Accepted, FindingStatus.Rejected };
        var ids = statuses.Select(_ => Guid.NewGuid()).ToArray();
        await CheckAsync(agency.Id, db =>
        {
            db.Listings.Add(listing);
            db.Findings.AddRange(statuses.Select((status, i) => new Finding
            {
                Id = ids[i], ListingId = listing.Id, CheckCode = "size_format", CheckVersion = 2,
                Kind = FindingKind.Confirmed, Severity = FindingSeverity.Polish, Source = FindingSource.Rule,
                Field = "title", CurrentValue = "150 sqm", SuggestedValue = "150 m²",
                Fingerprint = $"retired-size-{i}", Status = status, CreatedAt = Now,
                ClosedAt = status == FindingStatus.Open ? null : Now,
            }));
            return Task.CompletedTask;
        });
        var findings = await FindingsAsync(agency.Id);
        Assert.Equal(FindingStatus.Resolved, findings.Single(f => f.Id == ids[0]).Status);
        Assert.Equal(FindingStatus.Accepted, findings.Single(f => f.Id == ids[1]).Status);
        Assert.Equal(FindingStatus.Rejected, findings.Single(f => f.Id == ids[2]).Status);
        Assert.DoesNotContain(findings, f => f.CheckCode == "size_format" && f.Status == FindingStatus.Open);
        var (scope, db, _) = await ForAgencyAsync(agency.Id);
        await using var __ = scope;
        Assert.Equal(listing.Title, (await db.Listings.SingleAsync(l => l.Id == listing.Id)).Title);
    }

    [Theory]
    [InlineData("Commercial", FindingStatus.Resolved)]
    [InlineData("Office", FindingStatus.Open)]
    public async Task CheckRun_ClosesInvalidAiMissingDetailsWithoutReReviewingOrChangingDecisions(string category, FindingStatus expectedFloorStatus)
    {
        var agency = await _factory.CreateAgencyAsync();
        var listing = Apartment(floor: null, title: $"{category} property for rent");
        listing.Category = category;
        listing.Attributes.Clear();
        listing.Description = "Sea view, divided into 7 separate offices, on the 5th floor.";
        var source = new ListingSource
        {
            Id = Guid.NewGuid(), Name = "Website", Kind = ListingSourceKind.Website,
            Config = new()
            {
                ["attributes"] = JsonSerializer.SerializeToElement(new { property_type = new { selector = ".type" }, floor = new { selector = ".floor" } }),
            },
        };
        var ids = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        await CheckAsync(agency.Id, db =>
        {
            db.ListingSources.Add(source);
            db.Listings.Add(listing);
            db.Set<SourceListing>().Add(new SourceListing
            {
                Id = Guid.NewGuid(), SourceId = source.Id, ListingId = listing.Id, ExternalId = "A", LastSeenAt = Now,
            });
            var fields = new[] { "attributes.view", "attributes.property_type", "attributes.floor", "attributes.view" };
            db.Findings.AddRange(fields.Select((field, index) => new Finding
            {
                Id = ids[index], ListingId = listing.Id, Field = field, CheckCode = MissingInformation.AiCheckCode,
                Source = FindingSource.Ai, Kind = FindingKind.Likely, Severity = FindingSeverity.Missing,
                Fingerprint = $"old-missing-{index}", Status = index == 3 ? FindingStatus.Rejected : FindingStatus.Open,
                CreatedAt = Now,
            }));
            return Task.CompletedTask;
        });
        var findings = await FindingsAsync(agency.Id);
        Assert.Equal(FindingStatus.Resolved, findings.Single(f => f.Id == ids[0]).Status);
        Assert.Equal(FindingStatus.Resolved, findings.Single(f => f.Id == ids[1]).Status);
        Assert.Equal(expectedFloorStatus, findings.Single(f => f.Id == ids[2]).Status);
        Assert.Equal(FindingStatus.Rejected, findings.Single(f => f.Id == ids[3]).Status);
    }

    [Fact]
    public async Task CheckRun_ResolvesOldFilenameOnlyCoverSuggestions()
    {
        var agency = await _factory.CreateAgencyAsync();
        var listing = Apartment(cover: "https://cdn.example/OLX-sale-banner.jpg");
        var alternative = "https://cdn.example/interior.jpg";
        listing.Photos.Add(new ListingPhoto { ListingId = listing.Id, Position = 1, SourceUrl = alternative });
        var old = new Finding
        {
            Id = Guid.NewGuid(), ListingId = listing.Id, CheckCode = "shared_cover_photo", CheckVersion = 4,
            Source = FindingSource.Rule, Kind = FindingKind.Likely, Severity = FindingSeverity.Polish,
            Field = "photos", CurrentValue = listing.Photos[0].SourceUrl, SuggestedValue = alternative,
            Params = new() { ["reason"] = "banner", ["position"] = "2" },
            Fingerprint = CheckRunner.Fingerprint("shared_cover_photo", 4, "photos", alternative), CreatedAt = Now,
        };
        await CheckAsync(agency.Id, db =>
        {
            db.Listings.Add(listing);
            db.Findings.Add(old);
            return Task.CompletedTask;
        });
        var cover = Assert.Single(await FindingsAsync(agency.Id), f => f.CheckCode == "shared_cover_photo");
        Assert.Equal(old.Id, cover.Id);
        Assert.Equal(FindingStatus.Resolved, cover.Status);
    }

    [Fact]
    public async Task CheckRun_ResolvesCompatibleAiPropertyTypeFindings()
    {
        var agency = await _factory.CreateAgencyAsync();
        var listing = Apartment(title: "Office for sale");
        listing.Category = "Commercial";
        listing.Attributes["property_type"] = JsonSerializer.SerializeToElement("commercial");
        listing.Description = "Office for sale";
        var fields = new[] { "category", "attributes.property_type", "attributes.property_type" };
        var proposed = new[] { "Office", "office", "villa" };
        var ids = Enumerable.Range(0, fields.Length).Select(_ => Guid.NewGuid()).ToArray();
        await CheckAsync(agency.Id, db =>
        {
            db.Listings.Add(listing);
            db.Findings.AddRange(fields.Select((field, i) => new Finding
            {
                Id = ids[i], ListingId = listing.Id, Source = FindingSource.Ai, CheckCode = "ai_mismatch",
                CheckVersion = 3, Kind = FindingKind.Likely, Severity = FindingSeverity.Serious, Field = field,
                CurrentValue = "Commercial", SuggestedValue = proposed[i], Fingerprint = CheckRunner.Fingerprint("ai_mismatch", 3, field, proposed[i]),
                Params = new() { ["quote"] = "Office for sale" }, CreatedAt = Now,
            }));
            return Task.CompletedTask;
        });
        var findings = await FindingsAsync(agency.Id);
        Assert.Equal(FindingStatus.Resolved, findings.Single(f => f.Id == ids[0]).Status);
        Assert.Equal(FindingStatus.Resolved, findings.Single(f => f.Id == ids[1]).Status);
        Assert.Equal(FindingStatus.Open, findings.Single(f => f.Id == ids[2]).Status);
    }

    [Fact]
    public async Task CheckRun_ReconcilesAdvanceRentPaymentProposals_WithoutChangingReviewDecisions()
    {
        var agency = await _factory.CreateAgencyAsync();
        var cash = Rental("PAY1", "Cash", "1 month commission 6 months in advance");
        var installments = Rental("PAY2", "Installments Available", "450$ per month (3 months in advance)");
        var priorDecision = Rental("PAY3", "Installments Available", "450$ per month (3 months in advance)");
        var cashFinding = OldFinding(cash, "6 months in advance + 1 month commission");
        var installmentFinding = OldFinding(installments, "3 months in advance");
        var priorFinding = OldFinding(priorDecision, "3 months in advance");
        var rejected = OldFinding(priorDecision, "Cash");
        rejected.Status = FindingStatus.Rejected;
        await CheckAsync(agency.Id, db =>
        {
            db.Listings.AddRange(cash, installments, priorDecision);
            db.Findings.AddRange(cashFinding, installmentFinding, priorFinding, rejected);
            return Task.CompletedTask;
        });
        await CheckAsync(agency.Id); // idempotent: do not recreate the corrected suggestion
        var findings = (await FindingsAsync(agency.Id)).Where(f => f.CheckCode == "ai_mismatch").ToList();
        Assert.All(new[] { cashFinding.Id, installmentFinding.Id, priorFinding.Id }, id =>
            Assert.Equal(FindingStatus.Resolved, findings.Single(f => f.Id == id).Status));
        Assert.Equal(FindingStatus.Rejected, findings.Single(f => f.Id == rejected.Id).Status);
        var corrected = Assert.Single(findings, f => f.Status == FindingStatus.Open);
        Assert.Equal((installments.Id, "Installments Available", "Cash", FindingKind.Likely),
            (corrected.ListingId, corrected.CurrentValue, corrected.SuggestedValue, corrected.Kind));

        static Listing Rental(string reference, string payment, string description)
        {
            var listing = Apartment(@ref: reference, dealType: "rent", price: 450, title: "Apartment for rent");
            listing.Description = description;
            listing.Attributes["payment_terms"] = JsonSerializer.SerializeToElement(payment);
            return listing;
        }

        static Finding OldFinding(Listing listing, string proposal) => new()
        {
            Id = Guid.NewGuid(), ListingId = listing.Id, CheckCode = "ai_mismatch", CheckVersion = 3,
            Source = FindingSource.Ai, Kind = FindingKind.Likely, Severity = FindingSeverity.Serious,
            Field = "attributes.payment_terms", CurrentValue = listing.Attributes["payment_terms"].GetString(),
            SuggestedValue = proposal, Params = new() { ["quote"] = listing.Description! },
            Fingerprint = CheckRunner.Fingerprint("ai_mismatch", 3, "attributes.payment_terms", proposal),
            CreatedAt = Now,
        };
    }

    [Fact]
    public async Task CheckRun_RefreshesIncorrectAiCompletenessSuggestions_WithoutChangingReviewDecisions()
    {
        var agency = await _factory.CreateAgencyAsync();
        var listing = Apartment(floor: null);
        listing.Description = "First floor apartment with almost furnished interior. 2 underground parking spots.";
        var source = new ListingSource
        {
            Id = Guid.NewGuid(), Name = "Website", Kind = ListingSourceKind.Website,
            Config = new()
            {
                ["attributes"] = JsonSerializer.SerializeToElement(new
                {
                    floor = new { selector = ".floor" },
                    furnished = new { selector = ".furnishing" },
                    parking_spaces = new { selector = ".parking" },
                }),
            },
        };
        var ids = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        await CheckAsync(agency.Id, db =>
        {
            db.ListingSources.Add(source);
            db.Listings.Add(listing);
            db.Set<SourceListing>().Add(new SourceListing
            {
                Id = Guid.NewGuid(), SourceId = source.Id, ListingId = listing.Id, ExternalId = "B", LastSeenAt = Now,
            });
            var fields = new[] { "attributes.furnished", "attributes.floor", "attributes.parking_spaces", "attributes.furnished" };
            var values = new[] { "furnished", "2", "2", "furnished" };
            db.Findings.AddRange(fields.Select((field, index) => new Finding
            {
                Id = ids[index], ListingId = listing.Id, Field = field, CheckCode = MissingInformation.AiCheckCode,
                Source = FindingSource.Ai, Kind = FindingKind.Likely, Severity = FindingSeverity.Missing,
                SuggestedValue = values[index], Fingerprint = $"old-detail-{index}",
                Status = index == 3 ? FindingStatus.Rejected : FindingStatus.Open, CreatedAt = Now,
            }));
            return Task.CompletedTask;
        });
        var findings = await FindingsAsync(agency.Id);
        Assert.All(ids.Take(3), id => Assert.Equal(FindingStatus.Resolved, findings.Single(f => f.Id == id).Status));
        Assert.Equal(FindingStatus.Rejected, findings.Single(f => f.Id == ids[3]).Status);
        var current = findings.Where(f => f.Status == FindingStatus.Open && f.Severity == FindingSeverity.Missing).ToList();
        Assert.Contains(current, f => f.Field == "attributes.floor" && f.SuggestedValue == "1");
        Assert.Contains(current, f => f.Field == "attributes.furnished" && f.SuggestedValue == "semi_furnished");
        Assert.Single(current, f => f.Field == "attributes.parking_spaces" && f.SuggestedValue == "2");
    }

    [Fact]
    public async Task Endpoints_ShowTheAgencysFindings_AnotherAgencyGets404()
    {
        var agency = await _factory.CreateAgencyAsync();
        var other = await _factory.CreateAgencyAsync();
        var listing = Apartment(@ref: "CD600001", price: 1_200, title: "Apartment for rent", bedrooms: null);
        await CheckAsync(agency.Id, db =>
        {
            db.Listings.Add(listing);
            return Task.CompletedTask;
        });

        var viewer = await _factory.AddMemberAsync(agency);
        var forListing = await viewer.GetFromJsonAsync<List<FindingResponse>>($"/api/listings/{listing.Id}/findings", JsonDefaults.Options);
        Assert.Equal("deal_type_price", forListing![0].CheckCode);
        // No listing of this agency has bedrooms, so its source doesn't carry them: not asked for.
        Assert.DoesNotContain(forListing, f => f.CheckCode == "missing_field" && f.Field == "attributes.bedrooms");

        // A deal type is never a sure fix, even when the title proves it: it is a likely fix.
        var confirmed = await viewer.GetFromJsonAsync<FindingPage>("/api/findings?kind=likely&severity=serious", JsonDefaults.Options);
        var item = Assert.Single(confirmed!.Items);
        Assert.Equal(("CD600001", "rent"), (item.ListingRef, item.SuggestedValue));
        var summary = await viewer.GetFromJsonAsync<FindingSummary>("/api/findings/summary", JsonDefaults.Options);
        Assert.Equal(1, summary!.Listings);
        Assert.Equal(forListing.Count, summary.Counts.Sum(c => c.Count));
        Assert.Equal(HttpStatusCode.BadRequest, (await viewer.GetAsync("/api/findings?kind=maybe")).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await other.Owner.GetAsync($"/api/listings/{listing.Id}/findings")).StatusCode);
        Assert.Empty((await other.Owner.GetFromJsonAsync<FindingPage>("/api/findings", JsonDefaults.Options))!.Items);
        Assert.Empty((await other.Owner.GetFromJsonAsync<FindingSummary>("/api/findings/summary", JsonDefaults.Options))!.Counts);
    }
}
