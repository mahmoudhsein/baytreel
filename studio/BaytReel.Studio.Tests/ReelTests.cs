using System.Net;
using System.Net.Http.Json;
using BaytReel.Core.Common;
using BaytReel.Core.Products;
using BaytReel.Core.Tests.Infrastructure;
using BaytReel.Studio.Drafts;
using BaytReel.Studio.Social;

namespace BaytReel.Studio.Tests;

public sealed class ReelPlannerTests
{
    private static Draft Listing(string attributes = """{"size_sqm":130,"bedrooms":"2","bathrooms":2,"floor":4}""", string? deal = "sale") => new()
    {
        Source = "note",
        Note = "x",
        Title = "2-bedroom apartment for sale in Badaro",
        TitleAr = "شقة للبيع في بدارو",
        Category = "Apartment",
        Location = "Badaro",
        DealType = deal,
        PriceAmount = 210000,
        AttributesJson = attributes,
    };

    private static List<DraftPhoto> Photos(int count) => Enumerable.Range(0, count)
        .Select(i => new DraftPhoto { Id = Guid.CreateVersion7(), StorageKey = "k" + i, ContentType = "image/jpeg", Position = i }).ToList();

    [Fact]
    public void TheReelOpensWithTheCover_ThenSaysTheFactsInOrder_AndEndsOnPriceAndContact()
    {
        var photos = Photos(6);
        var plan = ReelPlanner.Plan(Listing(), photos, photos[3].Id, "+9611000000");

        Assert.Equal(photos[3].Id, plan.Frames[0].PhotoId);
        Assert.Equal([photos[3].Id, photos[0].Id, photos[1].Id, photos[2].Id, photos[4].Id, photos[5].Id], plan.Frames.Select(f => f.PhotoId));
        Assert.Equal(
            ["Apartment · Badaro", "130 m²", "2 bedrooms", "2 bathrooms", "Floor 4", "$210,000 · +9611000000"],
            plan.Frames.Select(f => f.TextEn));
        Assert.Equal("شقة للبيع في بدارو", plan.Frames[0].TextAr);
        Assert.Equal("130 م²", plan.Frames[1].TextAr);
        Assert.Equal((24, 4), (plan.TotalSeconds, plan.Frames[2].Seconds));
    }

    [Fact]
    public void AFactTheListingDoesNotHave_IsNeverSaid()
    {
        var plan = ReelPlanner.Plan(Listing("{}"), Photos(4), null, null);

        Assert.Equal(["Apartment · Badaro", "", "", "$210,000"], plan.Frames.Select(f => f.TextEn));
    }

    [Fact]
    public void ARentalSaysPerMonth_AFewPhotosMakeAShorterReel_AndNoPhotosMakeNone()
    {
        var plan = ReelPlanner.Plan(Listing(deal: "rent"), Photos(2), null, null);
        Assert.Equal(["Apartment · Badaro", "$210,000 / month"], plan.Frames.Select(f => f.TextEn));
        Assert.Equal("$210,000 / شهريًا", plan.Frames[1].TextAr);
        Assert.Equal(8, plan.TotalSeconds);

        var photos = Photos(10);
        Assert.Equal(ReelPlanner.MaxFrames, ReelPlanner.Plan(Listing(), photos, null, null).Frames.Count);
        Assert.Empty(ReelPlanner.Plan(Listing(), [], null, null).Frames);
    }
}

[Collection(StudioCollection.Name)]
public sealed class ReelEndpointTests(ApiFixture fixture)
{
    private readonly BaytReelApiFactory _factory = fixture.Factory;

    [Fact]
    public async Task TheReelPlanComesFromTheApprovedListing_WithPhotoLinks_AndIsPrivateToTheAgency()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Studio);
        var other = await _factory.CreateAgencyAsync(Product.Studio);
        var social = new SocialPostTests(fixture);
        var draftId = await social.ApprovedDraftAsync(agency);
        var created = (await (await agency.Owner.PostAsJsonAsync("/api/studio/posts", new { draftId })).Content.ReadFromJsonAsync<PostResponse>(JsonDefaults.Options))!;

        var reel = (await agency.Owner.GetFromJsonAsync<ReelResponse>($"/api/studio/posts/{created.Id}/reel", JsonDefaults.Options))!;
        var frame = Assert.Single(reel.Frames);
        Assert.Equal(4, reel.TotalSeconds);
        Assert.Equal("$210,000", frame.TextEn);
        using var http = new HttpClient();
        Assert.NotEmpty(await http.GetByteArrayAsync(frame.Url));

        Assert.Equal(HttpStatusCode.NotFound, (await other.Owner.GetAsync($"/api/studio/posts/{created.Id}/reel")).StatusCode);
    }
}
