using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Features.Auth;
using BaytReel.Core.Tests.Infrastructure;
using BaytReel.Core.Web;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Core.Tests;

[Collection(ApiCollection.Name)]
public sealed class SessionTests(ApiFixture fixture) : IAsyncLifetime
{
    // Its own factory: one address signs in several times, so no resend wait.
    private readonly BaytReelApiFactory _factory = fixture.CreateFactory(("Otp:ResendCooldown", "00:00:00"));

    private const string Chrome = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36";
    private const string IPhone = "Mozilla/5.0 (iPhone; CPU iPhone OS 18_1 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.1 Mobile/15E148 Safari/604.1";

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    private async Task<(HttpClient Client, VerifyOtpResponse SignIn)> SignInAsync(string email, string userAgent)
    {
        await _factory.CreateUserAsync(email);
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        (await client.RequestOtpAsync(email)).EnsureSuccessStatusCode();
        var verify = await client.VerifyOtpAsync(email, _factory.OtpSender.LastCodeFor(email));
        Assert.True(verify.IsSuccessStatusCode, await verify.Content.ReadAsStringAsync());
        var signIn = (await verify.Content.ReadFromJsonAsync<VerifyOtpResponse>(JsonDefaults.Options))!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", signIn.AccessToken);
        return (client, signIn);
    }

    [Fact]
    public async Task Sessions_AreListed_NewDevicesAudited_AndRevokedTokensRefused()
    {
        var email = TestEmails.Next();
        var (laptop, first) = await SignInAsync(email, Chrome);
        var (phoneClient, _) = await SignInAsync(email, IPhone);
        var (laptopAgain, _) = await SignInAsync(email, Chrome);

        var sessions = await laptop.GetFromJsonAsync<List<SessionResponse>>("/api/me/sessions", JsonDefaults.Options);
        Assert.Equal(3, sessions!.Count);
        Assert.Equal("Chrome on Windows", Assert.Single(sessions, s => s.Current).Device);
        Assert.Contains(sessions, s => s.Device == "Safari on iPhone");

        // Only the iPhone was new: the first sign-in has nothing to compare with, the third is a known device.
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            await using var db = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create();
            var audits = await db.AuditLog.Where(a => a.Action == "auth.new_device_sign_in" && a.EntityId == first.Me.Id.ToString()).ToListAsync();
            Assert.Equal("Safari on iPhone", Assert.Single(audits).After!.RootElement.GetProperty("device").GetString());
        }

        // End the iPhone's session from the laptop: its token stops working at once.
        var iphoneSession = sessions.Single(s => s.Device == "Safari on iPhone").Id;
        Assert.Equal(HttpStatusCode.NoContent, (await laptop.DeleteAsync($"/api/me/sessions/{iphoneSession}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await phoneClient.GetAsync("/api/me")).StatusCode);

        // Sign out everywhere else, then sign out here.
        Assert.Equal(HttpStatusCode.NoContent, (await laptop.DeleteAsync("/api/me/sessions")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await laptopAgain.GetAsync("/api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await laptop.GetAsync("/api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await laptop.PostAsync("/api/auth/sign-out", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await laptop.GetAsync("/api/me")).StatusCode);
    }

    [Fact]
    public async Task AnotherUsersSession_Is404_AndAdminsCanEndAllOfAUsersSessions()
    {
        var (alice, aliceSignIn) = await SignInAsync(TestEmails.Next(), Chrome);
        var (bob, _) = await SignInAsync(TestEmails.Next(), IPhone);
        var aliceSession = Assert.Single((await alice.GetFromJsonAsync<List<SessionResponse>>("/api/me/sessions", JsonDefaults.Options))!).Id;

        Assert.Equal(HttpStatusCode.NotFound, (await bob.DeleteAsync($"/api/me/sessions/{aliceSession}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await alice.GetAsync("/api/me")).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await bob.DeleteAsync($"/api/admin/users/{aliceSignIn.Me.Id}/sessions")).StatusCode);
        var admin = await _factory.AdminClientAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/admin/users/{aliceSignIn.Me.Id}/sessions")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await alice.GetAsync("/api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync($"/api/admin/users/{Guid.NewGuid()}/sessions")).StatusCode);
    }

    [Fact]
    public async Task EveryResponse_CarriesACorrelationId_KeepingOnlyWellFormedOnes()
    {
        var client = _factory.CreateClient();
        var plain = await client.GetAsync("/health");
        Assert.True(plain.Headers.TryGetValues(CorrelationMiddleware.Header, out var generated));
        Assert.Matches("^[0-9a-f]{32}$", generated!.Single());

        var kept = new HttpRequestMessage(HttpMethod.Get, "/health") { Headers = { { CorrelationMiddleware.Header, "web-1234" } } };
        Assert.Equal("web-1234", (await client.SendAsync(kept)).Headers.GetValues(CorrelationMiddleware.Header).Single());

        var bad = new HttpRequestMessage(HttpMethod.Get, "/health") { Headers = { { CorrelationMiddleware.Header, "x\" onload=<script>" } } };
        Assert.NotEqual("x\" onload=<script>", (await client.SendAsync(bad)).Headers.GetValues(CorrelationMiddleware.Header).Single());
    }

    [Theory]
    [InlineData(Chrome, "Chrome on Windows")]
    [InlineData(IPhone, "Safari on iPhone")]
    [InlineData("Mozilla/5.0 (Macintosh; Intel Mac OS X 14_0) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36 Edg/131.0", "Edge on Mac")]
    [InlineData("Mozilla/5.0 (Linux; Android 14) Gecko/20100101 Firefox/132.0", "Firefox on Android")]
    [InlineData(null, "Browser on unknown device")]
    public void DeviceLabels_AreShortSummaries(string? userAgent, string expected) =>
        Assert.Equal(expected, DeviceLabel.From(userAgent));
}
