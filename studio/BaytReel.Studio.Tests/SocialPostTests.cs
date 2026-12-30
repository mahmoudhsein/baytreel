using System.Net;
using System.Net.Http.Json;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Jobs;
using BaytReel.Core.Listings;
using BaytReel.Core.Products;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Tests.Infrastructure;
using BaytReel.Studio.Drafts;
using BaytReel.Studio.Social;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Studio.Tests;

[Collection(StudioCollection.Name)]
public sealed class SocialPostTests(ApiFixture fixture)
{
    private readonly BaytReelApiFactory _factory = fixture.Factory;

    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, .. new byte[200]];

    private const string Written = """
        {"title":"2-bedroom apartment for sale in Badaro","titleAr":null,"dealType":"sale","category":"Apartment","location":"Badaro","priceAmount":210000,
         "attributes":[{"name":"bedrooms","value":"2"}],"descriptionEn":"A 2-bedroom apartment in Badaro.","descriptionAr":null}
        """;

    private const string Captions = """
        {"captionEn":"2 bedrooms in Badaro, $210,000. Message us! #Badaro #LebanonRealEstate","captionAr":"غرفتا نوم في بدارو، 210,000$. راسلونا! #بدارو #عقارات_لبنان"}
        """;

    private async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<T>(JsonDefaults.Options))!;
    }

    /// <summary>A draft with one uploaded photo, written and approved.</summary>
    internal async Task<Guid> ApprovedDraftAsync(TestAgency agency, bool approve = true, BaytReelApiFactory? factory = null)
    {
        var host = factory ?? _factory;
        return await ApprovedDraftOnAsync(host, agency, approve);
    }

    private async Task<Guid> ApprovedDraftOnAsync(BaytReelApiFactory _factory, TestAgency agency, bool approve)
    {
        var start = await ReadAsync<PhotoUploadResponse>(await agency.Owner.PostAsJsonAsync("/api/studio/photos", new { contentType = "image/jpeg", sizeBytes = Jpeg.Length }));
        using (var http = new HttpClient())
        {
            var put = new ByteArrayContent(Jpeg);
            put.Headers.ContentType = new("image/jpeg");
            (await http.PutAsync(start.UploadUrl, put)).EnsureSuccessStatusCode();
        }

        (await agency.Owner.PostAsync($"/api/studio/photos/{start.Id}/complete", null)).EnsureSuccessStatusCode();
        var draft = await ReadAsync<DraftResponse>(await agency.Owner.PostAsJsonAsync("/api/studio/drafts", new { note = "badaro 2 bed 210k", photoIds = new[] { start.Id } }));
        _factory.Ai.Answer(Written);
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agency.Id);
            await scope.ServiceProvider.GetRequiredService<WriteDraftHandler>()
                .HandleAsync(new WriteDraft(draft.Id), new JobContext(Guid.NewGuid(), WriteDraftHandler.JobType, agency.Id, 1, 3), default);
        }

        if (approve)
        {
            (await agency.Owner.PostAsync($"/api/studio/drafts/{draft.Id}/create-listing", null)).EnsureSuccessStatusCode();
        }

        return draft.Id;
    }

    private async Task WritePostAsync(Guid agencyId, Guid postId, int attempt = 1)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agencyId);
        await scope.ServiceProvider.GetRequiredService<WritePostHandler>()
            .HandleAsync(new WritePost(postId), new JobContext(Guid.NewGuid(), WritePostHandler.JobType, agencyId, attempt, 3), default);
    }

    [Fact]
    public async Task APost_IsWrittenFromTheApprovedListing_AndStaffEditAndRewriteIt()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Studio);
        var draftId = await ApprovedDraftAsync(agency);

        var overview = await ReadAsync<PostsOverview>(await agency.Owner.GetAsync("/api/studio/posts"));
        var listing = Assert.Single(overview.Listings);
        Assert.Equal((draftId, "2-bedroom apartment for sale in Badaro"), (listing.Id, listing.Title));
        Assert.NotNull(listing.Cover);

        var created = await ReadAsync<PostResponse>(await agency.Owner.PostAsJsonAsync("/api/studio/posts", new { draftId }));
        Assert.Equal("ready", created.Status);
        Assert.Null(created.CaptionEn);
        Assert.False(created.WriterFailed);
        var beforeGeneration = _factory.Ai.Requests.Count;
        await WritePostAsync(agency.Id, created.Id); // no queued generation; a stray job is harmless
        Assert.Equal(beforeGeneration, _factory.Ai.Requests.Count);
        var generation = await ReadAsync<PostResponse>(await agency.Owner.PostAsync($"/api/studio/posts/{created.Id}/rewrite", null));
        Assert.Equal("writing", generation.Status);
        Assert.Equal(HttpStatusCode.Conflict, (await agency.Owner.PostAsync($"/api/studio/posts/{created.Id}/rewrite", null)).StatusCode);
        _factory.Ai.Answer(Captions);
        await WritePostAsync(agency.Id, created.Id);

        var post = await ReadAsync<PostResponse>(await agency.Owner.GetAsync($"/api/studio/posts/{created.Id}"));
        Assert.Equal(("ready", false), (post.Status, post.WriterFailed));
        Assert.Contains("Badaro", post.CaptionEn);
        Assert.Contains("بدارو", post.CaptionAr);
        Assert.Single(post.Photos);
        Assert.Equal(post.Photos[0].Id, post.CoverPhotoId);
        Assert.Equal(("Badaro", 210000L), (post.Frame.Location, post.Frame.PriceAmount));
        Assert.StartsWith("Agency ", post.Frame.AgencyNameEn);

        // Only the listing's confirmed facts and the agency's details reach the model, as data.
        var request = _factory.Ai.Requests.Last();
        Assert.Contains("210000", request.User);
        Assert.Contains("Agency ", request.User);
        Assert.DoesNotContain("210000", request.System);
        Assert.DoesNotContain("badaro 2 bed", request.User);

        var edited = await ReadAsync<PostResponse>(await agency.Owner.PutAsJsonAsync(
            $"/api/studio/posts/{created.Id}", new { captionEn = "Edited caption", captionAr = (string?)null, coverPhotoId = post.Photos[0].Id }));
        Assert.Equal("Edited caption", edited.CaptionEn);
        Assert.Null(edited.CaptionAr);

        var again = await ReadAsync<PostResponse>(await agency.Owner.PostAsync($"/api/studio/posts/{created.Id}/rewrite", null));
        Assert.Equal("writing", again.Status);
        Assert.Equal(HttpStatusCode.Conflict, (await agency.Owner.PutAsJsonAsync($"/api/studio/posts/{created.Id}", new { captionEn = "x" })).StatusCode);
        _factory.Ai.Answer(Captions);
        await WritePostAsync(agency.Id, created.Id);
        Assert.Contains("Badaro", (await ReadAsync<PostResponse>(await agency.Owner.GetAsync($"/api/studio/posts/{created.Id}"))).CaptionEn);

        var list = await ReadAsync<PostsOverview>(await agency.Owner.GetAsync("/api/studio/posts"));
        Assert.Equal(created.Id, Assert.Single(list.Posts).Id);
    }

    private const string AllFormats = """
        {"captionEn":"Instagram caption #Badaro","captionAr":"وصف انستغرام #بدارو","storyEn":"Badaro\n2 bedrooms\n$210,000","storyAr":"بدارو\nغرفتا نوم\n210,000$",
         "facebookEn":"A 2-bedroom apartment in Badaro. Message us!","facebookAr":"شقة من غرفتي نوم في بدارو. راسلونا!"}
        """;

    [Fact]
    public async Task WritesOnlyTheRequestedFormats()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Studio);
        var draftId = await ApprovedDraftAsync(agency);

        var created = await ReadAsync<PostResponse>(await agency.Owner.PostAsJsonAsync(
            "/api/studio/posts", new { draftId, formats = new[] { "facebook_post", "instagram_story" } }));
        Assert.Equal(new[] { "instagram_story", "facebook_post" }, created.Formats.ToArray());
        (await agency.Owner.PostAsync($"/api/studio/posts/{created.Id}/rewrite", null)).EnsureSuccessStatusCode();
        _factory.Ai.Answer(AllFormats);
        await WritePostAsync(agency.Id, created.Id);

        var post = await ReadAsync<PostResponse>(await agency.Owner.GetAsync($"/api/studio/posts/{created.Id}"));
        Assert.Null(post.CaptionEn);
        Assert.Null(post.CaptionAr);
        Assert.Contains("2 bedrooms", post.StoryEn);
        Assert.Contains("بدارو", post.StoryAr);
        Assert.Contains("Message us", post.FacebookEn);
        Assert.Contains("راسلونا", post.FacebookAr);
        Assert.Contains("instagram_story", _factory.Ai.Requests.Last().User);

        var edited = await ReadAsync<PostResponse>(await agency.Owner.PutAsJsonAsync(
            $"/api/studio/posts/{created.Id}", new { storyEn = "Short", facebookEn = "Longer text", coverPhotoId = post.Photos[0].Id }));
        Assert.Equal(("Short", "Longer text", (string?)null), (edited.StoryEn, edited.FacebookEn, edited.StoryAr));

        var none = await agency.Owner.PostAsJsonAsync("/api/studio/posts", new { draftId, formats = new[] { "tiktok" } });
        Assert.Equal(HttpStatusCode.BadRequest, none.StatusCode);
        var empty = await agency.Owner.PostAsJsonAsync("/api/studio/posts", new { draftId, formats = Array.Empty<string>() });
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
    }

    [Fact]
    public async Task Preview_SavesOnlyChosenFormatsAndLanguages()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Studio);
        var draftId = await ApprovedDraftAsync(agency);
        var created = await ReadAsync<PostResponse>(await agency.Owner.PostAsJsonAsync(
            "/api/studio/posts", new { draftId, formats = PostFormats.All }));
        (await agency.Owner.PostAsync($"/api/studio/posts/{created.Id}/rewrite", null)).EnsureSuccessStatusCode();
        _factory.Ai.Answer(AllFormats);
        await WritePostAsync(agency.Id, created.Id);
        var edited = await ReadAsync<PostResponse>(await agency.Owner.PutAsJsonAsync(
            $"/api/studio/posts/{created.Id}", new { formats = new[] { "facebook_post" }, captionEn = "Unselected", facebookAr = "نص" }));
        Assert.Equal(new[] { "facebook_post" }, edited.Formats.ToArray());
        Assert.Null(edited.CaptionEn);
        Assert.Null(edited.FacebookEn);
        Assert.Equal("نص", edited.FacebookAr);
        var summary = Assert.Single((await ReadAsync<PostsOverview>(await agency.Owner.GetAsync("/api/studio/posts"))).Posts);
        Assert.Equal(new[] { "facebook_post" }, summary.Formats.ToArray());
        Assert.Equal(new[] { "ar" }, summary.Languages.ToArray());
    }

    [Fact]
    public async Task ManualCaptionsCanBeSavedWithoutAi()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Studio);
        var draftId = await ApprovedDraftAsync(agency);
        var calls = _factory.Ai.Requests.Count;
        var created = await ReadAsync<PostResponse>(await agency.Owner.PostAsJsonAsync("/api/studio/posts", new { draftId }));
        Assert.Equal("ready", created.Status);
        var edited = await ReadAsync<PostResponse>(await agency.Owner.PutAsJsonAsync(
            $"/api/studio/posts/{created.Id}", new { captionEn = "Written manually" }));
        Assert.Equal("Written manually", edited.CaptionEn);
        Assert.Equal(calls, _factory.Ai.Requests.Count);
    }

    [Fact]
    public async Task OnlyApprovedListingsGetPosts_AndTheCoverMustBeOneOfTheirPhotos()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Studio);
        var pending = await ApprovedDraftAsync(agency, approve: false);
        Assert.Equal(HttpStatusCode.Conflict, (await agency.Owner.PostAsJsonAsync("/api/studio/posts", new { draftId = pending })).StatusCode);
        Assert.Empty((await ReadAsync<PostsOverview>(await agency.Owner.GetAsync("/api/studio/posts"))).Listings);

        var approved = await ApprovedDraftAsync(agency);
        var bad = await agency.Owner.PostAsJsonAsync("/api/studio/posts", new { draftId = approved, coverPhotoId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    [Fact]
    public async Task WhenTheWriterFails_ThePostOpensForStaffToWriteByHand_WithTheReason()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Studio);
        var draftId = await ApprovedDraftAsync(agency);
        var created = await ReadAsync<PostResponse>(await agency.Owner.PostAsJsonAsync("/api/studio/posts", new { draftId }));

        (await agency.Owner.PostAsync($"/api/studio/posts/{created.Id}/rewrite", null)).EnsureSuccessStatusCode();
        _factory.Ai.Fail("provider_error", "AnthropicBadRequestException: example");
        await WritePostAsync(agency.Id, created.Id);

        var post = await ReadAsync<PostResponse>(await agency.Owner.GetAsync($"/api/studio/posts/{created.Id}"));
        Assert.Equal(("ready", true, "provider_error", "AnthropicBadRequestException: example"), (post.Status, post.WriterFailed, post.WriterError, post.WriterDetail));
        Assert.Null(post.CaptionEn);
        var typed = await agency.Owner.PutAsJsonAsync($"/api/studio/posts/{created.Id}", new { captionEn = "Written by hand" });
        Assert.Equal("Written by hand", (await ReadAsync<PostResponse>(typed)).CaptionEn);
    }

    [Fact]
    public async Task DeletesAPost_ButNotWhileItIsBeingWritten_AndKeepsTheDraft()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Studio);
        var draftId = await ApprovedDraftAsync(agency);
        var created = await ReadAsync<PostResponse>(await agency.Owner.PostAsJsonAsync("/api/studio/posts", new { draftId }));

        (await agency.Owner.PostAsync($"/api/studio/posts/{created.Id}/rewrite", null)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Conflict, (await agency.Owner.DeleteAsync($"/api/studio/posts/{created.Id}")).StatusCode);
        _factory.Ai.Answer(Captions);
        await WritePostAsync(agency.Id, created.Id);

        Assert.Equal(HttpStatusCode.NoContent, (await agency.Owner.DeleteAsync($"/api/studio/posts/{created.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await agency.Owner.GetAsync($"/api/studio/posts/{created.Id}")).StatusCode);
        var overview = await ReadAsync<PostsOverview>(await agency.Owner.GetAsync("/api/studio/posts"));
        Assert.Empty(overview.Posts);
        Assert.Single(overview.Listings);
    }

    [Fact]
    public async Task DeletingADraft_TakesItsPostsAndPhotosWithIt()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Studio);
        var draftId = await ApprovedDraftAsync(agency);
        var created = await ReadAsync<PostResponse>(await agency.Owner.PostAsJsonAsync("/api/studio/posts", new { draftId }));

        Assert.Equal(HttpStatusCode.NoContent, (await agency.Owner.DeleteAsync($"/api/studio/drafts/{draftId}")).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await agency.Owner.GetAsync($"/api/studio/drafts/{draftId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await agency.Owner.GetAsync($"/api/studio/posts/{created.Id}")).StatusCode);
        var overview = await ReadAsync<PostsOverview>(await agency.Owner.GetAsync("/api/studio/posts"));
        Assert.Empty(overview.Listings);
        Assert.Empty(overview.Posts);
    }

    [Fact]
    public async Task APhotoCanBeRemovedFromAnApprovedDraft_AndItsPostStillOpens()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Studio);
        var draftId = await ApprovedDraftAsync(agency);
        var created = await ReadAsync<PostResponse>(await agency.Owner.PostAsJsonAsync("/api/studio/posts", new { draftId }));
        var photoId = Assert.Single(created.Photos).Id;

        Assert.Equal(HttpStatusCode.NoContent, (await agency.Owner.DeleteAsync($"/api/studio/photos/{photoId}")).StatusCode);

        var post = await ReadAsync<PostResponse>(await agency.Owner.GetAsync($"/api/studio/posts/{created.Id}"));
        Assert.Empty(post.Photos);
        Assert.Null(post.CoverPhotoId);
    }

    [Fact]
    public async Task AnotherAgencysPosts_AreNotFound()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Studio);
        var other = await _factory.CreateAgencyAsync(Product.Studio);
        var draftId = await ApprovedDraftAsync(agency);
        var created = await ReadAsync<PostResponse>(await agency.Owner.PostAsJsonAsync("/api/studio/posts", new { draftId }));

        Assert.Equal(HttpStatusCode.NotFound, (await other.Owner.GetAsync($"/api/studio/posts/{created.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Owner.PutAsJsonAsync($"/api/studio/posts/{created.Id}", new { captionEn = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Owner.PostAsync($"/api/studio/posts/{created.Id}/rewrite", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Owner.DeleteAsync($"/api/studio/posts/{created.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Owner.PostAsJsonAsync("/api/studio/posts", new { draftId })).StatusCode);
        Assert.Empty((await ReadAsync<PostsOverview>(await other.Owner.GetAsync("/api/studio/posts"))).Posts);
    }

    [Fact]
    public async Task PostsNeedStudioSwitchedOn()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        Assert.Equal(HttpStatusCode.NotFound, (await agency.Owner.GetAsync("/api/studio/posts")).StatusCode);
    }

    private async Task<Guid> AddListingAsync(TestAgency agency, string title, int photos, PricePeriod? period = null)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agency.Id);
        var core = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        var id = Guid.NewGuid();
        core.Listings.Add(new Listing
        {
            Id = id,
            Vertical = "real_estate",
            Title = title,
            DealType = period == PricePeriod.Monthly ? "rent" : "sale",
            Category = "apartment",
            PricePeriod = period,
            PriceAmount = 150000,
            PriceCurrency = "USD",
            Location = "Hamra",
            ContentHash = "x",
            Photos = Enumerable.Range(0, photos).Select(i => new ListingPhoto { ListingId = id, Position = i, SourceUrl = $"https://cdn.example/{id:N}/{i}.jpg" }).ToList(),
        });
        await core.SaveChangesAsync();
        return id;
    }

    [Fact]
    public async Task MyListings_ShowOnlyListingsWithPhotos_AndCanBeSearched()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Studio);
        var withPhotos = await AddListingAsync(agency, "Sea view flat in Hamra", 2, PricePeriod.Monthly);
        await AddListingAsync(agency, "Flat without photos in Hamra", 0);

        var all = await ReadAsync<List<PostableSyncedListing>>(await agency.Owner.GetAsync("/api/studio/posts/listings"));
        Assert.Equal(withPhotos, Assert.Single(all).Id);
        Assert.NotNull(all[0].Cover);
        Assert.Equal("apartment", all[0].Category);
        Assert.Equal("rent", all[0].DealType);
        Assert.Equal(PricePeriod.Monthly, all[0].PricePeriod);

        Assert.Single(await ReadAsync<List<PostableSyncedListing>>(await agency.Owner.GetAsync("/api/studio/posts/listings?search=sea")));
        Assert.Empty(await ReadAsync<List<PostableSyncedListing>>(await agency.Owner.GetAsync("/api/studio/posts/listings?search=zzz")));

        var other = await _factory.CreateAgencyAsync(Product.Studio);
        Assert.Empty(await ReadAsync<List<PostableSyncedListing>>(await other.Owner.GetAsync("/api/studio/posts/listings")));
        Assert.Equal(HttpStatusCode.NotFound, (await other.Owner.PostAsJsonAsync("/api/studio/posts", new { listingId = withPhotos })).StatusCode);
    }

    [Fact]
    public async Task APost_CanBeMadeFromAListing_ButNotFromOneWithoutPhotos()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Studio);
        var listingId = await AddListingAsync(agency, "Sea view flat in Hamra", 1, PricePeriod.Monthly);
        var bare = await AddListingAsync(agency, "No photos", 0);

        var created = await ReadAsync<PostResponse>(await agency.Owner.PostAsJsonAsync("/api/studio/posts", new { listingId }));
        Assert.Equal((null, listingId), (created.DraftId, created.ListingId));
        Assert.Equal(PricePeriod.Monthly, created.Frame.PricePeriod);
        Assert.Equal(HttpStatusCode.Conflict, (await agency.Owner.PostAsJsonAsync("/api/studio/posts", new { listingId = bare })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await agency.Owner.PostAsJsonAsync("/api/studio/posts", new { })).StatusCode);

        var list = await ReadAsync<PostsOverview>(await agency.Owner.GetAsync("/api/studio/posts"));
        var summary = Assert.Single(list.Posts);
        Assert.Equal(("Sea view flat in Hamra", listingId), (summary.Title, summary.ListingId));
    }

    [Fact]
    public void PhotoCopier_RecognisesPicturesByTheirFirstBytes()
    {
        Assert.Equal(".jpg", ListingPhotoCopier.Sniff(Jpeg)?.Extension);
        Assert.Equal(".png", ListingPhotoCopier.Sniff([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0])?.Extension);
        Assert.Null(ListingPhotoCopier.Sniff("<html>"u8));
    }
}
