using System.Net;
using System.Net.Http.Json;
using BaytReel.Assistant.WhatsApp;
using BaytReel.Core.Products;
using BaytReel.Core.Tests.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BaytReel.Assistant.Tests;

/// <summary>The admin's connection test: token, phone number ID and webhook, each with a reason when it fails.</summary>
public sealed class WhatsAppCheckTests
{
    private sealed class MetaStub(Func<HttpRequestMessage, (HttpStatusCode Status, string Body)> answer) : HttpMessageHandler, IHttpClientFactory
    {
        public List<string> Calls { get; } = [];

        public HttpClient CreateClient(string name) => new(this);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls.Add($"{request.Method} {request.RequestUri!.AbsolutePath}");
            var (status, body) = answer(request);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }

    private static readonly DateTimeOffset Now = new(2026, 12, 16, 10, 0, 0, TimeSpan.Zero);

    private static readonly WebhookState Healthy = new(Now, Now, "accepted");

    private static (HttpStatusCode, string) Error(int code, string message, int? subcode = null) =>
        (HttpStatusCode.BadRequest, System.Text.Json.JsonSerializer.Serialize(new { error = new { message, code, error_subcode = subcode } }));

    private static (HttpStatusCode, string) Ok(string path) =>
        path.EndsWith("subscribed_apps") ? (HttpStatusCode.OK, """{"data":[{"id":"1"}]}""") : (HttpStatusCode.OK, """{"display_phone_number":"+961 3 555 111"}""");

    private static Task<WhatsAppCheck> RunAsync(MetaStub meta, WebhookState state, string? waba = "999") =>
        new WhatsAppSubscription(meta, Options.Create(new WhatsAppOptions()), NullLogger<WhatsAppSubscription>.Instance)
            .CheckAsync(waba, "12345", "token", state, CancellationToken.None);

    [Fact]
    public async Task EverythingRight_PassesAllThree()
    {
        var result = await RunAsync(new MetaStub(r => Ok(r.RequestUri!.AbsolutePath)), Healthy);

        Assert.Equal(CheckStatus.Pass, result.Token.Status);
        Assert.Equal(CheckStatus.Pass, result.Number.Status);
        Assert.Equal(CheckStatus.Pass, result.Webhook.Status);
        Assert.Equal("+961 3 555 111", result.NumberName);
    }

    [Fact]
    public async Task AnExpiredToken_FailsTheTokenAndSkipsTheRest()
    {
        var result = await RunAsync(new MetaStub(_ => Error(190, "Error validating access token: Session has expired", 463)), Healthy);

        Assert.Equal("token_expired", result.Token.Reason);
        Assert.Equal(CheckStatus.Skipped, result.Number.Status);
        Assert.Equal(CheckStatus.Skipped, result.Webhook.Status);
    }

    [Fact]
    public async Task ARejectedToken_IsInvalid_NotExpired()
    {
        var result = await RunAsync(new MetaStub(_ => Error(190, "Invalid OAuth access token")), Healthy);

        Assert.Equal("token_invalid", result.Token.Reason);
    }

    [Fact]
    public async Task AnUnknownPhoneNumberId_FailsOnlyTheNumber_AndTheTokenPasses()
    {
        var result = await RunAsync(
            new MetaStub(r => r.RequestUri!.AbsolutePath.EndsWith("12345") ? Error(100, "Unsupported get request") : Ok(r.RequestUri.AbsolutePath)), Healthy);

        Assert.Equal(CheckStatus.Pass, result.Token.Status);
        Assert.Equal("number_not_found", result.Number.Reason);
        Assert.Equal(CheckStatus.Pass, result.Webhook.Status);
    }

    [Fact]
    public async Task MetaNotReachable_FailsTheTokenWithThatReason()
    {
        var meta = new MetaStub(_ => throw new HttpRequestException("down"));
        var result = await RunAsync(meta, Healthy);

        Assert.Equal("meta_unreachable", result.Token.Reason);
    }

    [Theory]
    [InlineData(null, null, null, "not_verified")]
    [InlineData(true, true, "bad_signature", "bad_signature")]
    [InlineData(true, false, null, "not_receiving")]
    public async Task TheWebhook_ExplainsWhyItDoesNotWork(bool? verified, bool? called, string? lastResult, string reason)
    {
        var state = new WebhookState(verified == true ? Now : null, called == true ? Now : null, lastResult);

        var result = await RunAsync(new MetaStub(r => Ok(r.RequestUri!.AbsolutePath)), state);

        Assert.Equal(CheckStatus.Fail, result.Webhook.Status);
        Assert.Equal(reason, result.Webhook.Reason);
    }

    [Fact]
    public async Task AnUnsubscribedBusinessAccount_FailsTheWebhook_AfterTryingToSubscribe()
    {
        var meta = new MetaStub(r => r.Method == HttpMethod.Get && r.RequestUri!.AbsolutePath.EndsWith("subscribed_apps")
            ? (HttpStatusCode.OK, """{"data":[]}""")
            : Ok(r.RequestUri!.AbsolutePath));

        var result = await RunAsync(meta, Healthy);

        Assert.Equal("not_subscribed", result.Webhook.Reason);
        Assert.Contains(meta.Calls, c => c.StartsWith("POST") && c.EndsWith("subscribed_apps"));
    }

    [Fact]
    public async Task WithoutABusinessAccountId_TheWebhookCannotBeChecked()
    {
        var result = await RunAsync(new MetaStub(r => Ok(r.RequestUri!.AbsolutePath)), Healthy, waba: null);

        Assert.Equal("no_business_account", result.Webhook.Reason);
    }
}

[Collection(AssistantCollection.Name)]
public sealed class WhatsAppStaffStatusTests(ApiFixture fixture)
{
    private readonly BaytReelApiFactory _factory = fixture.Factory;

    [Fact]
    public async Task Staff_SeeOnlyWhetherWhatsAppIsConnected_AndOtherAgenciesAreNotAffected()
    {
        var one = await _factory.CreateAgencyAsync(Product.Assistant);
        var two = await _factory.CreateAgencyAsync(Product.Assistant);
        var admin = await _factory.AdminClientAsync();
        var put = await admin.PutAsJsonAsync($"/api/admin/agencies/{one.Id}/whatsapp",
            new { phoneNumberId = "123456789012", businessAccountId = "1234567890", accessToken = "tok", appSecret = "sec" });
        Assert.True(put.IsSuccessStatusCode);

        var before = await one.Owner.GetStringAsync("/api/assistant/whatsapp/status");
        var other = await two.Owner.GetStringAsync("/api/assistant/whatsapp/status");

        // Saved but not yet confirmed by Meta: not connected. Nothing else is in the answer.
        Assert.Equal("""{"connected":false}""", before);
        Assert.Equal("""{"connected":false}""", other);
    }

    [Fact]
    public async Task AnAgencyWithoutAssistant_Gets404()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);

        Assert.Equal(HttpStatusCode.NotFound, (await agency.Owner.GetAsync("/api/assistant/whatsapp/status")).StatusCode);
    }
}
