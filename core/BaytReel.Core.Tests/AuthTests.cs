using System.Net;
using System.Net.Http.Json;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Features.Auth;
using BaytReel.Core.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Core.Tests;

[Collection(ApiCollection.Name)]
public class AuthTests(ApiFixture fixture)
{
    private readonly BaytReelApiFactory _factory = fixture.Factory;

    [Theory]
    [InlineData("71 557 121")]
    [InlineData("name@")]
    [InlineData("Name <name@example.com>")]
    [InlineData("name@localhost")]
    public async Task RequestOtp_RejectsAnythingButAnEmail(string input)
    {
        var response = await _factory.CreateClient().RequestOtpAsync(input);

        await response.AssertValidationErrorAsync("email", ValidationCodes.InvalidEmail);
    }

    [Fact]
    public async Task RequestOtp_NormalizesTheEmail_AndEmailsTheCode()
    {
        var email = await _factory.CreateUserAsync();

        var response = await _factory.CreateClient().RequestOtpAsync("  " + email.ToUpperInvariant() + " ");

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<RequestOtpResponse>();
        Assert.Equal(email, body!.Email);
        Assert.Equal(300, body.ExpiresInSeconds);
        Assert.True(_factory.OtpSender.WasSentTo(email));
    }

    [Fact]
    public async Task UnknownEmail_GetsTheSameAnswer_ButNoEmail_AndCannotSignIn()
    {
        var client = _factory.CreateClient();
        var email = TestEmails.Next();

        var response = await client.RequestOtpAsync(email);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(email, (await response.Content.ReadFromJsonAsync<RequestOtpResponse>())!.Email);
        Assert.False(_factory.OtpSender.WasSentTo(email));
        // The resend wait applies as for a real account, so the answers don't tell them apart.
        await (await client.RequestOtpAsync(email)).AssertProblemAsync(HttpStatusCode.TooManyRequests, AuthErrorCodes.OtpTooSoon);
        await (await client.VerifyOtpAsync(email, "123456")).AssertProblemAsync(HttpStatusCode.BadRequest, AuthErrorCodes.OtpInvalid);
        await using var scope = _factory.Services.CreateAsyncScope();
        await using var db = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create();
        Assert.False(await db.Users.AnyAsync(u => u.Email == email));
    }

    [Fact]
    public async Task SignIn_UserWithoutAgency_HasNoAgencies()
    {
        var client = _factory.CreateClient();
        var email = await _factory.CreateUserAsync();

        var signIn = await client.SignInAsync(_factory, email);

        Assert.Equal(email, signIn.Me.Email);
        Assert.Empty(signIn.Me.Agencies);
        Assert.False(signIn.Me.IsPlatformAdmin);
    }

    [Fact]
    public async Task SignIn_PlatformAdmin_GetsAnAccountOnFirstSignIn()
    {
        await using var factory = fixture.CreateFactory();
        var signIn = await factory.CreateClient().SignInAsync(factory, factory.AdminEmail);

        Assert.Equal(factory.AdminEmail, signIn.Me.Email);
        Assert.True(signIn.Me.IsPlatformAdmin);
    }

    [Fact]
    public async Task SignIn_AddedUser_SignsInWithTheEmailTheAdminTyped()
    {
        var agency = await _factory.CreateAgencyAsync();
        var email = TestEmails.Next();
        var admin = await _factory.AdminClientAsync();
        (await admin.PostAsJsonAsync($"/api/admin/agencies/{agency.Id}/users", new { email = email.ToUpperInvariant() }))
            .EnsureSuccessStatusCode();

        var signIn = await _factory.CreateClient().SignInAsync(_factory, email);

        Assert.Equal(agency.Id, Assert.Single(signIn.Me.Agencies).Id);
    }

    [Fact]
    public async Task SignIn_WrongCode_IsRejected_AndCodeIsSingleUse()
    {
        var client = _factory.CreateClient();
        var email = await _factory.CreateUserAsync();
        (await client.RequestOtpAsync(email)).EnsureSuccessStatusCode();
        var code = _factory.OtpSender.LastCodeFor(email);
        var wrong = code == "000000" ? "111111" : "000000";

        await (await client.VerifyOtpAsync(email, wrong)).AssertProblemAsync(HttpStatusCode.BadRequest, AuthErrorCodes.OtpInvalid);
        Assert.Equal(HttpStatusCode.OK, (await client.VerifyOtpAsync(email, code)).StatusCode);
        await (await client.VerifyOtpAsync(email, code)).AssertProblemAsync(HttpStatusCode.BadRequest, AuthErrorCodes.OtpInvalid);
    }

    [Fact]
    public async Task SignIn_ExpiredCode_IsRejected()
    {
        await using var factory = fixture.CreateFactory();
        var client = factory.CreateClient();
        var email = await factory.CreateUserAsync();
        (await client.RequestOtpAsync(email)).EnsureSuccessStatusCode();

        factory.Time.Advance(TimeSpan.FromMinutes(6));

        await (await client.VerifyOtpAsync(email, factory.OtpSender.LastCodeFor(email)))
            .AssertProblemAsync(HttpStatusCode.BadRequest, AuthErrorCodes.OtpExpired);
    }

    [Fact]
    public async Task Me_RequiresSignIn()
    {
        var response = await _factory.CreateClient().GetAsync("/api/me");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Me_ListsTheAgenciesTheUserBelongsTo()
    {
        var agency = await _factory.CreateAgencyAsync();

        var me = await agency.Owner.GetFromJsonAsync<MeResponse>("/api/me", JsonDefaults.Options);

        var only = Assert.Single(me!.Agencies);
        Assert.Equal(agency.Id, only.Id);
        Assert.Equal(Tenancy.MemberRole.Staff, only.Role);
    }
}
