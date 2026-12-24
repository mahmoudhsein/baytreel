using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BaytReel.Core.Security;
using BaytReel.Studio.Social.Share;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace BaytReel.Studio.Tests;

/// <summary>Sharing's pieces that need no database: the Zernio v2 client, the webhook parser, the status rules and the signature.</summary>
public sealed class SocialShareUnitTests
{
    private sealed class Zernio(Func<HttpRequestMessage, string, HttpResponseMessage> answer) : HttpMessageHandler, IHttpClientFactory
    {
        public List<(HttpMethod Method, string Url, string? Authorization, string? IdempotencyKey, string Body)> Requests { get; } = [];

        public HttpClient CreateClient(string name) => new(this);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.Method, request.RequestUri!.ToString(), request.Headers.Authorization?.ToString(),
                request.Headers.TryGetValues("Idempotency-Key", out var key) ? key.Single() : null, body));
            return answer(request, body);
        }
    }

    private sealed class Settings(Dictionary<string, string?> values) : Microsoft.Extensions.Configuration.IConfiguration
    {
        public string? this[string key] { get => values.GetValueOrDefault(key); set => values[key] = value; }

        public IEnumerable<Microsoft.Extensions.Configuration.IConfigurationSection> GetChildren() => throw new NotSupportedException();

        public Microsoft.Extensions.Primitives.IChangeToken GetReloadToken() => throw new NotSupportedException();

        public Microsoft.Extensions.Configuration.IConfigurationSection GetSection(string key) => throw new NotSupportedException();
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string json) => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static ZernioSocialClient Client(Zernio zernio) =>
        new(zernio, Options.Create(new SocialShareOptions { ApiKey = "sk_test_key", ApiBaseUrl = "https://api.example.test/v2" }));

    [Fact]
    public async Task Profiles_AreCreatedOnV2_WithTheKeyAndAnIdempotencyKey()
    {
        var zernio = new Zernio((_, _) => Json(HttpStatusCode.Created, """{"id":"prof_1","name":"A","externalId":"br-1"}"""));
        var id = await Client(zernio).CreateProfileAsync("Agency A", "br-1", "idem-1", default);

        Assert.Equal("prof_1", id);
        var request = Assert.Single(zernio.Requests);
        Assert.Equal("https://api.example.test/v2/profiles", request.Url);
        Assert.Equal("Bearer sk_test_key", request.Authorization);
        Assert.Equal("idem-1", request.IdempotencyKey);
        using var body = JsonDocument.Parse(request.Body);
        Assert.Equal("br-1", body.RootElement.GetProperty("externalId").GetString());
    }

    [Fact]
    public async Task AConnection_AsksForZernioOwnPicker_AndReturnsTheLoginAddress()
    {
        var zernio = new Zernio((_, _) => Json(HttpStatusCode.Created, """{"id":"c1","status":"awaiting_authorization","authUrl":"https://connect.example.test/x","accountIds":[]}"""));
        var connection = await Client(zernio).StartConnectionAsync("facebook", "prof_1", "https://app.example.test/studio/social", default);

        Assert.Equal("https://connect.example.test/x", connection.AuthUrl);
        using var body = JsonDocument.Parse(zernio.Requests[0].Body);
        Assert.Equal("facebook", body.RootElement.GetProperty("platform").GetString());
        Assert.Equal("prof_1", body.RootElement.GetProperty("profileId").GetString());
        Assert.True(body.RootElement.GetProperty("hostedSelection").GetBoolean());
    }

    [Fact]
    public async Task Uploading_PutsTheBytesWithoutTheKey_ThenCompletes()
    {
        var zernio = new Zernio((request, _) => request.Method.Method switch
        {
            "POST" when request.RequestUri!.AbsolutePath.EndsWith("/media/uploads") => Json(HttpStatusCode.Created, """{"id":"up1","uploadUrl":"https://storage.example.test/u?sig=1","url":"https://media.example.test/a.jpg","expiresIn":3600}"""),
            "PUT" => new HttpResponseMessage(HttpStatusCode.OK),
            _ => Json(HttpStatusCode.OK, """{"url":"https://media.example.test/final.jpg"}"""),
        });
        var url = await Client(zernio).UploadImageAsync(new MemoryStream([0xFF, 0xD8, 0xFF, 1]), 4, "a.jpg", "idem-up", default);

        Assert.Equal("https://media.example.test/final.jpg", url);
        var put = zernio.Requests.Single(r => r.Method == HttpMethod.Put);
        Assert.Null(put.Authorization);
        Assert.StartsWith("https://storage.example.test/u", put.Url);
        Assert.Equal(3, zernio.Requests.Count);
    }

    [Fact]
    public async Task APost_GoesToOneAccount_PublishNow_WithTheIdempotencyKey()
    {
        var zernio = new Zernio((_, _) => Json(HttpStatusCode.Accepted, """{"id":"post_1","status":"publishing","platforms":[{"platform":"instagram","accountId":"acc_1","status":"pending"}]}"""));
        var post = await Client(zernio).CreatePostAsync("prof_1", "instagram", "acc_1", "Hello", ["https://media.example.test/a.jpg"], "pub-1", "pub-1", default);

        Assert.Equal("post_1", post.Id);
        Assert.Equal("pending", post.Platforms[0].Status);
        var request = zernio.Requests[0];
        Assert.Equal("pub-1", request.IdempotencyKey);
        using var body = JsonDocument.Parse(request.Body);
        Assert.True(body.RootElement.GetProperty("publishNow").GetBoolean());
        Assert.False(body.RootElement.TryGetProperty("profileId", out _));
        Assert.Equal("image", body.RootElement.GetProperty("mediaItems")[0].GetProperty("type").GetString());
        Assert.Equal("acc_1", body.RootElement.GetProperty("platforms")[0].GetProperty("accountId").GetString());
    }

    [Theory]
    [InlineData(402, """{"error":{"code":"payment_required","message":"Add a card","retryable":false}}""", "payment_required", false)]
    [InlineData(429, """{"error":{"code":"rate_limited","message":"Slow down"}}""", "rate_limited", true)]
    [InlineData(500, "oops", null, true)]
    [InlineData(409, """{"error":"Duplicate"}""", null, false)]
    public async Task Errors_AreReadAsTyped_AndSayWhetherToRetry(int status, string body, string? code, bool retryable)
    {
        var zernio = new Zernio((_, _) => Json((HttpStatusCode)status, body));
        var error = await Assert.ThrowsAsync<ZernioApiException>(() => Client(zernio).GetPostAsync("p", default));

        Assert.Equal(status, error.Status);
        Assert.Equal(code, error.Code);
        Assert.Equal(retryable, error.Retryable);
    }

    [Fact]
    public async Task ADisconnectOfAnAccountZernioDoesNotHave_CountsAsDone()
    {
        var zernio = new Zernio((_, _) => Json(HttpStatusCode.NotFound, """{"error":{"code":"account_not_found","message":"x"}}"""));
        await Client(zernio).DisconnectAccountAsync("acc_gone", default);
    }

    [Fact]
    public async Task WithoutAKey_NothingIsSent()
    {
        var zernio = new Zernio((_, _) => Json(HttpStatusCode.OK, "{}"));
        var client = new ZernioSocialClient(zernio, Options.Create(new SocialShareOptions()));
        var error = await Assert.ThrowsAsync<ZernioApiException>(() => client.GetPostAsync("p", default));

        Assert.Equal("not_configured", error.Code);
        Assert.Empty(zernio.Requests);
    }

    [Fact]
    public void TheWhatsAppSettings_FillWhatIsEmpty()
    {
        var configuration = new Settings(new Dictionary<string, string?>
        {
            ["Assistant:Zernio:ApiKey"] = "sk_shared",
            ["Assistant:Zernio:WebBaseUrl"] = "https://app.example.test",
            ["Assistant:Zernio:WebhookSecret"] = "shared-secret",
        });
        var own = new SocialShareOptions { WebhookSecret = "own-secret" };
        SocialShareOptions.FillFromAssistant(own, configuration);

        Assert.Equal("sk_shared", own.ApiKey);
        Assert.Equal("own-secret", own.WebhookSecret);
        Assert.True(own.CanConnect);
    }

    [Fact]
    public void ThePostPayload_IsReadInTheV1AndV2Shapes()
    {
        const string v1 = """
            {"id":"evt_1","event":"post.published","profiles":[{"externalId":"br-abc"}],
             "post":{"id":"post_1","status":"published","platforms":[{"platform":"facebook","accountId":"acc_1","status":"published","publishedUrl":"https://facebook.com/1"}]}}
            """;
        const string v2 = """{"id":"evt_2","type":"post.failed","profiles":[{"externalId":"br-abc"}],"data":{"object":{"id":"post_2","status":"failed","platforms":[{"platform":"instagram","accountId":"acc_2","status":"failed","error":"Bad ratio"}]}}}""";

        var first = SocialWebhookPayload.Parse(JsonDocument.Parse(v1).RootElement, new HeaderDictionary());
        Assert.Equal(("post.published", "evt_1", "post_1"), (first.Event, first.EventId, first.PostId));
        Assert.Equal(["br-abc"], first.ProfileKeys);
        Assert.Equal("https://facebook.com/1", first.Legs[0].Url);

        var second = SocialWebhookPayload.Parse(JsonDocument.Parse(v2).RootElement, new HeaderDictionary());
        Assert.Equal(("post.failed", "post_2"), (second.Event, second.PostId));
        Assert.Equal("Bad ratio", second.Legs[0].Error);
    }

    [Fact]
    public void OnlyTheEventsSharingUses_AreTaken()
    {
        Assert.True(SocialWebhookPayload.IsUsed("post.published"));
        Assert.True(SocialWebhookPayload.IsUsed("account.disconnected"));
        Assert.False(SocialWebhookPayload.IsUsed("webhook.test"));
        Assert.False(SocialWebhookPayload.IsUsed("message.received"));
        Assert.False(SocialWebhookPayload.IsUsed(null));
    }

    private static SocialPublication Publication(PublicationStatus status = PublicationStatus.Publishing) => new()
    {
        Platform = "instagram", ZernioAccountId = "acc_1", Caption = "x", Status = status, ZernioPostId = "post_1",
    };

    [Fact]
    public void APublishedPost_IsFinal_ButAFailureCanBeFollowedByASuccess()
    {
        var now = DateTimeOffset.UtcNow;
        var publication = Publication();
        Assert.True(PublicationUpdater.Apply(publication, "failed", null, "Bad ratio", "failed", now));
        Assert.Equal((PublicationStatus.Failed, "platform_failed", "Bad ratio"), (publication.Status, publication.Error, publication.ErrorDetail));

        Assert.True(PublicationUpdater.Apply(publication, "published", "https://instagram.com/p/1", null, "published", now));
        Assert.Equal((PublicationStatus.Published, "https://instagram.com/p/1", (string?)null), (publication.Status, publication.PublishedUrl, publication.Error));

        Assert.False(PublicationUpdater.Apply(publication, "failed", null, "late", "failed", now));
        Assert.Equal(PublicationStatus.Published, publication.Status);
    }

    [Fact]
    public void AStillPendingPost_ChangesNothing()
    {
        var publication = Publication();
        Assert.False(PublicationUpdater.Apply(publication, "pending", null, null, "publishing", DateTimeOffset.UtcNow));
        Assert.Equal(PublicationStatus.Publishing, publication.Status);
    }

    [Fact]
    public void AZernioPost_IsMatchedToItsAccount()
    {
        var publication = Publication();
        var post = new ZernioPost("post_1", "published", [new ZernioPostLeg("instagram", "acc_1", "published", "https://instagram.com/p/9", null)]);
        Assert.True(PublicationUpdater.ApplyPost(publication, post, DateTimeOffset.UtcNow));
        Assert.Equal("https://instagram.com/p/9", publication.PublishedUrl);
    }

    [Fact]
    public void Signatures_AreAcceptedInBothVersions_AndRefusedWhenWrong()
    {
        const string secret = "whsec_c2VjcmV0LWJ5dGVz";
        var body = Encoding.UTF8.GetBytes("""{"event":"post.published"}""");

        var v1 = new HeaderDictionary { ["X-Zernio-Signature"] = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body)).ToLowerInvariant() };
        Assert.True(ZernioWebhookSignature.IsValid(v1, body, secret));

        var signed = Encoding.UTF8.GetBytes("msg_1.1700000000.").Concat(body).ToArray();
        var v2 = new HeaderDictionary
        {
            ["webhook-id"] = "msg_1",
            ["webhook-timestamp"] = "1700000000",
            ["webhook-signature"] = "v1," + Convert.ToBase64String(HMACSHA256.HashData(Convert.FromBase64String("c2VjcmV0LWJ5dGVz"), signed)),
        };
        Assert.True(ZernioWebhookSignature.IsValid(v2, body, secret));
        Assert.False(ZernioWebhookSignature.IsValid(v2, Encoding.UTF8.GetBytes("{}"), secret));
        Assert.False(ZernioWebhookSignature.IsValid(new HeaderDictionary(), body, secret));
    }
}
