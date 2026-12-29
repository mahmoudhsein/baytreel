using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Jobs;
using BaytReel.Core.Products;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Tests.Infrastructure;
using BaytReel.Studio.Data;
using BaytReel.Studio.Social;
using BaytReel.Studio.Social.Share;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Studio.Tests;

/// <summary>Sharing posts to Facebook and Instagram through Zernio, with Zernio answered by a stub (never the real service).</summary>
[Collection(StudioCollection.Name)]
public sealed class SocialShareTests : IAsyncLifetime
{
    private const string WebhookSecret = "social-test-secret";

    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, .. new byte[200]];

    private readonly ZernioStub _zernio = new();
    private readonly BaytReelApiFactory _factory;
    private readonly SocialPostTests _posts;

    public SocialShareTests(ApiFixture fixture)
    {
        _factory = fixture.CreateFactory(
            services => services.AddHttpClient(ZernioSocialClient.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => _zernio),
            ("Studio:Social:ApiKey", "sk_test_key"),
            ("Studio:Social:WebhookSecret", WebhookSecret),
            ("Studio:Social:WebBaseUrl", "https://app.example.test"),
            ("Studio:Social:ApiBaseUrl", "https://api.zernio.test/v2"));
        _posts = new SocialPostTests(fixture);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    /// <summary>Answers Zernio's v2 calls like the real one, and remembers what it was asked.</summary>
    private sealed class ZernioStub : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Path, string? IdempotencyKey, string Body)> Requests { get; } = [];

        public string PostStatus { get; set; } = "publishing";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            var path = request.RequestUri!.AbsolutePath;
            lock (Requests)
            {
                Requests.Add((request.Method, path + request.RequestUri.Query, request.Headers.TryGetValues("Idempotency-Key", out var key) ? key.Single() : null, body));
            }

            static HttpResponseMessage Json(HttpStatusCode status, string json) => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            return (request.Method.Method, path) switch
            {
                ("POST", "/v2/profiles") => Json(HttpStatusCode.Created, """{"id":"prof_1"}"""),
                ("POST", "/v2/connections") => Json(HttpStatusCode.Created, """{"id":"conn_1","status":"awaiting_authorization","authUrl":"https://connect.zernio.test/login","accountIds":[]}"""),
                ("GET", "/v2/accounts") => Json(HttpStatusCode.OK, """
                    {"data":[{"id":"acc_fb","platform":"facebook","profileId":"prof_1","username":"agency.page","displayName":"Agency Page","needsReconnection":false},
                             {"id":"acc_ig","platform":"instagram","profileId":"prof_1","username":"agency","displayName":"Agency","needsReconnection":false},
                             {"id":"acc_x","platform":"twitter","profileId":"prof_1","username":"x","displayName":"X","needsReconnection":false}],
                     "pagination":{"nextCursor":null,"hasMore":false}}
                    """),
                ("DELETE", _) when path.StartsWith("/v2/accounts/") => Json(HttpStatusCode.Accepted, "{}"),
                ("POST", "/v2/media/uploads") => Json(HttpStatusCode.Created, """{"id":"up1","uploadUrl":"https://storage.zernio.test/u","url":"https://media.zernio.test/a.jpg","expiresIn":3600}"""),
                ("PUT", _) => new HttpResponseMessage(HttpStatusCode.OK),
                ("POST", "/v2/media/uploads/up1/complete") => Json(HttpStatusCode.OK, """{"url":"https://media.zernio.test/a.jpg"}"""),
                ("POST", "/v2/posts") => Json(HttpStatusCode.Accepted, $$"""{"id":"post_1","status":"{{PostStatus}}","platforms":[{"platform":"instagram","accountId":"acc_ig","status":"pending"}]}"""),
                _ => Json(HttpStatusCode.NotFound, """{"error":{"code":"not_found","message":"x"}}"""),
            };
        }
    }

    private async Task<SocialShareStatus> ConnectAsync(TestAgency agency)
    {
        var link = await agency.Owner.PostAsJsonAsync("/api/studio/social/connect-link", new { platform = "facebook", redirectUrl = "https://app.example.test/studio/social" });
        link.EnsureSuccessStatusCode();
        var sync = await agency.Owner.PostAsync("/api/studio/social/sync", null);
        sync.EnsureSuccessStatusCode();
        return (await sync.Content.ReadFromJsonAsync<SocialShareStatus>(JsonDefaults.Options))!;
    }

    private async Task<Guid> UploadImageAsync(TestAgency agency, Guid postId, byte[]? bytes = null)
    {
        bytes ??= Jpeg;
        var start = await agency.Owner.PostAsJsonAsync("/api/studio/social/images", new { postId, sizeBytes = bytes.Length });
        start.EnsureSuccessStatusCode();
        var image = (await start.Content.ReadFromJsonAsync<ShareImageResponse>(JsonDefaults.Options))!;
        using var http = new HttpClient();
        var put = new ByteArrayContent(bytes);
        put.Headers.ContentType = new("image/jpeg");
        (await http.PutAsync(image.UploadUrl, put)).EnsureSuccessStatusCode();
        return image.Id;
    }

    private async Task<Guid> ReadyPostAsync(TestAgency agency)
    {
        var draftId = await _posts.ApprovedDraftAsync(agency, factory: _factory);
        var created = await agency.Owner.PostAsJsonAsync("/api/studio/posts", new { draftId, formats = new[] { "instagram_post" } });
        created.EnsureSuccessStatusCode();
        var post = (await created.Content.ReadFromJsonAsync<PostResponse>(JsonDefaults.Options))!;
        await using var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agency.Id);
        var studio = scope.ServiceProvider.GetRequiredService<StudioDbContext>();
        var row = await studio.SocialPosts.SingleAsync(p => p.Id == post.Id);
        row.Status = PostStatus.Ready;
        await studio.SaveChangesAsync();
        return post.Id;
    }

    private async Task RunAsync<T>(Guid agencyId, T payload, string jobType) where T : class
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agencyId);
        var context = new JobContext(Guid.NewGuid(), jobType, agencyId, 1, 3);
        switch (payload)
        {
            case PublishPublication p:
                await scope.ServiceProvider.GetRequiredService<PublishPublicationHandler>().HandleAsync(p, context, default);
                break;
            case ProcessSocialEvent e:
                await scope.ServiceProvider.GetRequiredService<ProcessSocialEventHandler>().HandleAsync(e, context, default);
                break;
        }
    }

    private async Task<HttpResponseMessage> WebhookAsync(string body, string? secret = WebhookSecret)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/studio/social/webhook") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Add("X-Zernio-Signature", Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret ?? "x"), Encoding.UTF8.GetBytes(body))).ToLowerInvariant());
        return await _factory.CreateClient().SendAsync(request);
    }

    [Fact]
    public async Task Connecting_MakesTheAgencysProfileOnce_AndSavesOnlyFacebookAndInstagramPages()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Studio);

        var status = await ConnectAsync(agency);
        await ConnectAsync(agency);

        Assert.Equal(["facebook", "instagram"], status.Accounts.Select(a => a.Platform).Order());
        Assert.Equal(1, _zernio.Requests.Count(r => r.Method == HttpMethod.Post && r.Path == "/v2/profiles" && r.IdempotencyKey == $"baytreel-profile-{agency.Id:N}"));
        var connect = _zernio.Requests.Last(r => r.Path == "/v2/connections");
        Assert.Contains("\"profileId\":\"prof_1\"", connect.Body);
        // The profile's externalId is a random key (never the agency id) that routes webhooks back.
        var profile = _zernio.Requests.First(r => r.Path == "/v2/profiles").Body;
        Assert.DoesNotContain(agency.Id.ToString("N"), profile.Replace("baytreel-profile-", string.Empty));
    }

    [Fact]
    public async Task ARedirectOutsideTheWebApp_IsRefused()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Studio);
        var response = await agency.Owner.PostAsJsonAsync("/api/studio/social/connect-link", new { platform = "facebook", redirectUrl = "https://evil.example.test/" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task AnotherAgencysUser_GetsNotFound_ForTheAccountsAndPostsOfThisOne()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Studio);
        var other = await _factory.CreateAgencyAsync(Product.Studio);
        var status = await ConnectAsync(agency);
        var postId = await ReadyPostAsync(agency);

        Assert.Equal(HttpStatusCode.NotFound, (await other.Owner.DeleteAsync($"/api/studio/social/accounts/{status.Accounts[0].Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Owner.GetAsync($"/api/studio/social/posts/{postId}/publications")).StatusCode);
        var publish = await other.Owner.PostAsJsonAsync($"/api/studio/social/posts/{postId}/publish", new { targets = new[] { new { accountId = status.Accounts[0].Id, caption = "x", imageIds = new[] { Guid.NewGuid() } } } });
        Assert.Equal(HttpStatusCode.NotFound, publish.StatusCode);
        Assert.Empty((await other.Owner.GetFromJsonAsync<SocialShareStatus>("/api/studio/social/status", JsonDefaults.Options))!.Accounts);
    }

    [Fact]
    public async Task Publishing_IsApprovedByAPerson_HandedToZernio_AndFinishedByTheWebhook()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Studio);
        var status = await ConnectAsync(agency);
        var instagram = status.Accounts.Single(a => a.Platform == "instagram");
        var postId = await ReadyPostAsync(agency);
        var imageId = await UploadImageAsync(agency, postId);

        var publish = await agency.Owner.PostAsJsonAsync($"/api/studio/social/posts/{postId}/publish",
            new { targets = new[] { new { accountId = instagram.Id, caption = "2 bedrooms in Badaro", imageIds = new[] { imageId } } } });
        publish.EnsureSuccessStatusCode();
        var queued = (await publish.Content.ReadFromJsonAsync<List<PublicationResponse>>(JsonDefaults.Options))!.Single();
        Assert.Equal("queued", queued.Status);
        Assert.Equal(instagram.Id, queued.AccountId);
        var pendingSummary = Assert.Single((await agency.Owner.GetFromJsonAsync<PostsOverview>("/api/studio/posts", JsonDefaults.Options))!.Posts);
        Assert.Equal(new PostPlatformStatus("instagram", "publishing"), Assert.Single(pendingSummary.Publications!));

        // The job hands it to Zernio: the image first, then one post for that one account, with the publication id as idempotency key.
        await RunAsync(agency.Id, new PublishPublication(queued.Id), PublishPublicationHandler.JobType);
        var create = _zernio.Requests.Last(r => r.Method == HttpMethod.Post && r.Path == "/v2/posts");
        Assert.Equal(queued.Id.ToString(), create.IdempotencyKey);
        Assert.Contains("\"accountId\":\"acc_ig\"", create.Body);
        Assert.Contains("https://media.zernio.test/a.jpg", create.Body);
        var publications = (await agency.Owner.GetFromJsonAsync<List<PublicationResponse>>($"/api/studio/social/posts/{postId}/publications", JsonDefaults.Options))!;
        Assert.Equal("publishing", publications.Single().Status);

        // Running the job twice does not post twice.
        await RunAsync(agency.Id, new PublishPublication(queued.Id), PublishPublicationHandler.JobType);
        Assert.Equal(1, _zernio.Requests.Count(r => r.Method == HttpMethod.Post && r.Path == "/v2/posts"));

        // The result arrives by webhook, found by the profile's externalId; the same event twice is stored once.
        var externalKey = await ExternalKeyAsync(agency.Id);
        var body = """{"id":"evt_1","event":"post.published","profiles":[{"externalId":"EXTERNAL_KEY"}],"post":{"id":"post_1","status":"published","platforms":[{"platform":"instagram","accountId":"acc_ig","status":"published","publishedUrl":"https://instagram.com/p/abc"}]}}""".Replace("EXTERNAL_KEY", externalKey);
        Assert.Equal(HttpStatusCode.OK, (await WebhookAsync(body)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await WebhookAsync(body)).StatusCode);
        await ProcessStoredEventsAsync(agency.Id);

        publications = (await agency.Owner.GetFromJsonAsync<List<PublicationResponse>>($"/api/studio/social/posts/{postId}/publications", JsonDefaults.Options))!;
        Assert.Equal(("published", "https://instagram.com/p/abc"), (publications.Single().Status, publications.Single().PublishedUrl));
        var publishedSummary = Assert.Single((await agency.Owner.GetFromJsonAsync<PostsOverview>("/api/studio/posts", JsonDefaults.Options))!.Posts);
        Assert.Equal(new PostPlatformStatus("instagram", "published"), Assert.Single(publishedSummary.Publications!));
        await using var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agency.Id);
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<StudioDbContext>().SocialWebhookEvents.CountAsync());
    }

    [Fact]
    public async Task APostThatFailsAtThePlatform_ShowsWhy_AndADisconnectedPageNeedsReconnecting()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Studio);
        var status = await ConnectAsync(agency);
        var instagram = status.Accounts.Single(a => a.Platform == "instagram");
        var postId = await ReadyPostAsync(agency);
        var imageId = await UploadImageAsync(agency, postId);
        var queued = (await (await agency.Owner.PostAsJsonAsync($"/api/studio/social/posts/{postId}/publish",
            new { targets = new[] { new { accountId = instagram.Id, caption = "Hello", imageIds = new[] { imageId } } } })).Content.ReadFromJsonAsync<List<PublicationResponse>>(JsonDefaults.Options))!.Single();
        await RunAsync(agency.Id, new PublishPublication(queued.Id), PublishPublicationHandler.JobType);
        var key = await ExternalKeyAsync(agency.Id);

        await WebhookAsync("""{"id":"evt_f","event":"post.failed","profiles":[{"externalId":"EXTERNAL_KEY"}],"post":{"id":"post_1","status":"failed","platforms":[{"platform":"instagram","accountId":"acc_ig","status":"failed","error":"Image ratio not allowed"}]}}""".Replace("EXTERNAL_KEY", key));
        await WebhookAsync("""{"id":"evt_d","event":"account.disconnected","profiles":[{"externalId":"EXTERNAL_KEY"}],"account":{"accountId":"acc_ig","platform":"instagram","disconnectionType":"unintentional"}}""".Replace("EXTERNAL_KEY", key));
        await ProcessStoredEventsAsync(agency.Id);

        var publication = (await agency.Owner.GetFromJsonAsync<List<PublicationResponse>>($"/api/studio/social/posts/{postId}/publications", JsonDefaults.Options))!.Single();
        Assert.Equal(("failed", "Image ratio not allowed"), (publication.Status, publication.ErrorDetail));
        Assert.True((await agency.Owner.GetFromJsonAsync<SocialShareStatus>("/api/studio/social/status", JsonDefaults.Options))!.Accounts.Single(a => a.Platform == "instagram").NeedsReconnect);

        // A page that needs reconnecting can't be published to until it is connected again.
        var again = await agency.Owner.PostAsJsonAsync($"/api/studio/social/posts/{postId}/publish",
            new { targets = new[] { new { accountId = instagram.Id, caption = "Hello", imageIds = new[] { imageId } } } });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [Fact]
    public async Task ABadSignature_IsRefused_AndAnImageThatIsNotAJpeg_IsRefused()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await WebhookAsync("""{"id":"x","event":"post.published"}""", secret: "wrong")).StatusCode);

        var agency = await _factory.CreateAgencyAsync(Product.Studio);
        var status = await ConnectAsync(agency);
        var postId = await ReadyPostAsync(agency);
        var png = await UploadImageAsync(agency, postId, [0x89, 0x50, 0x4E, 0x47, .. new byte[100]]);
        var response = await agency.Owner.PostAsJsonAsync($"/api/studio/social/posts/{postId}/publish",
            new { targets = new[] { new { accountId = status.Accounts[0].Id, caption = "Hello", imageIds = new[] { png } } } });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await agency.Owner.PostAsJsonAsync("/api/studio/social/images", new { postId, sizeBytes = SocialShare.MaxImageBytes + 1 })).StatusCode);
    }

    private async Task<string> ExternalKeyAsync(Guid agencyId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agencyId);
        return (await scope.ServiceProvider.GetRequiredService<StudioDbContext>().ZernioProfiles.SingleAsync()).ExternalKey;
    }

    private async Task ProcessStoredEventsAsync(Guid agencyId)
    {
        List<Guid> ids;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agencyId);
            ids = await scope.ServiceProvider.GetRequiredService<StudioDbContext>().SocialWebhookEvents.OrderBy(e => e.ReceivedAt).Select(e => e.Id).ToListAsync();
        }

        foreach (var id in ids)
        {
            await RunAsync(agencyId, new ProcessSocialEvent(id), ProcessSocialEventHandler.JobType);
        }
    }
}
