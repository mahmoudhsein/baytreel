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
    public async Task RequestOtp_NormalizesTheEmail_AndEmailsAPlatformAdminTheCode()
    {
        await using var factory = fixture.CreateFactory();
        var email = factory.AdminEmail;

        var response = await factory.CreateClient().RequestOtpAsync("  " + email.ToUpperInvariant() + " ");

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<RequestOtpResponse>();
        Assert.Equal(email, body!.Email);
        Assert.Equal(300, body.ExpiresInSeconds);
        Assert.True(factory.OtpSender.WasSentTo(email));
    }

    [Fact]
    public async Task AgencyUsers_GetNoCode_TheySignInWithTheirPassword()
    {
        var agency = await _factory.CreateAgencyAsync();
        var client = _factory.CreateClient();

        Assert.Equal(HttpStatusCode.Accepted, (await client.RequestOtpAsync(agency.OwnerEmail)).StatusCode);
        Assert.False(_factory.OtpSender.WasSentTo(agency.OwnerEmail));
        var signIn = await (await client.PasswordSignInAsync(" " + agency.OwnerEmail.ToUpperInvariant())).Content
            .ReadFromJsonAsync<VerifyOtpResponse>(JsonDefaults.Options);
        Assert.Equal(agency.Id, Assert.Single(signIn!.Me.Agencies).Id);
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
    public async Task SignUp_WithTheAgencyCode_JoinsItAsStaff_AndSignsIn()
    {
        var agency = await _factory.CreateAgencyAsync();
        var client = _factory.CreateClient();
        var email = TestEmails.Next();

        var response = await client.PostAsJsonAsync("/api/auth/sign-up",
            new { agencyCode = agency.Code, email = email.ToUpperInvariant(), password = TestClients.Password, name = " Rana ", language = "ar" });

        response.EnsureSuccessStatusCode();
        var signUp = (await response.Content.ReadFromJsonAsync<VerifyOtpResponse>(JsonDefaults.Options))!;
        Assert.Equal((email, "Rana", "ar"), (signUp.Me.Email, signUp.Me.Name, signUp.Me.Language));
        var mine = Assert.Single(signUp.Me.Agencies);
        Assert.Equal((agency.Id, Tenancy.MemberRole.Staff), (mine.Id, mine.Role));
        // Joining twice says to sign in instead.
        await (await client.SignUpAsync(agency.Code, email, "Rana")).AssertProblemAsync(HttpStatusCode.Conflict, Features.Members.MemberErrorCodes.AlreadyMember);
    }

    [Fact]
    public async Task SignUp_ChecksEveryField()
    {
        var response = await _factory.CreateClient().PostAsJsonAsync("/api/auth/sign-up", new { agencyCode = " ", email = "nope", password = "short", name = "" });

        await response.AssertValidationErrorAsync("agencyCode", ValidationCodes.Required);
        await response.AssertValidationErrorAsync("email", ValidationCodes.InvalidEmail);
        await response.AssertValidationErrorAsync("password", ValidationCodes.TooShort);
        await response.AssertValidationErrorAsync("name", ValidationCodes.Required);
        await (await _factory.CreateClient().SignUpAsync("NOPE-222222", TestEmails.Next(), "X"))
            .AssertProblemAsync(HttpStatusCode.BadRequest, PasswordErrorCodes.AgencyCodeInvalid);
    }

    [Fact]
    public async Task SignUp_NeverTakesOverAnExistingAccount_OrAnAdminsEmail()
    {
        var first = await _factory.CreateAgencyAsync();
        var second = await _factory.CreateAgencyAsync();
        var client = _factory.CreateClient();

        // Someone else's email is never taken over, and even with that account's password a second agency's code
        // doesn't add a second agency: each user belongs to exactly one.
        await (await client.SignUpAsync(second.Code, first.OwnerEmail, "Impostor", "another long password"))
            .AssertProblemAsync(HttpStatusCode.Conflict, PasswordErrorCodes.EmailTaken);
        await (await client.SignUpAsync(second.Code, first.OwnerEmail, "Owner"))
            .AssertProblemAsync(HttpStatusCode.Conflict, Features.Members.MemberErrorCodes.BelongsToAnotherAgency);
        await using (var check = _factory.Services.CreateAsyncScope())
        {
            await using var checkDb = check.ServiceProvider.GetRequiredService<IPlatformDb>().Create();
            Assert.False(await checkDb.Memberships.AnyAsync(m => m.AgencyId == second.Id && m.User!.Email == first.OwnerEmail));
        }

        // A platform admin's address comes from configuration and can't be claimed with an agency code.
        await (await client.SignUpAsync(first.Code, _factory.AdminEmail, "Admin")).AssertProblemAsync(HttpStatusCode.Conflict, PasswordErrorCodes.EmailTaken);
        await using var scope = _factory.Services.CreateAsyncScope();
        await using var db = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create();
        Assert.False(await db.Memberships.AnyAsync(m => m.AgencyId == first.Id && m.User!.Email == _factory.AdminEmail));
    }

    [Fact]
    public async Task SignIn_AWrongPasswordAndAnUnknownEmail_GetTheSameAnswer_AndTooManyLockTheAccount()
    {
        await using var factory = fixture.CreateFactory();
        var email = await factory.CreateUserAsync();
        var client = factory.CreateClient();

        await (await client.PasswordSignInAsync(TestEmails.Next())).AssertProblemAsync(HttpStatusCode.BadRequest, PasswordErrorCodes.InvalidCredentials);
        await (await client.PostAsJsonAsync("/api/auth/sign-in", new { email, password = "" })).AssertValidationErrorAsync("password", ValidationCodes.Required);
        for (var i = 0; i < 5; i++)
        {
            await (await client.PasswordSignInAsync(email, "wrong password " + i)).AssertProblemAsync(HttpStatusCode.BadRequest, PasswordErrorCodes.InvalidCredentials);
        }

        // Locked: even the right password waits.
        var locked = await client.PasswordSignInAsync(email);
        await locked.AssertProblemAsync(HttpStatusCode.TooManyRequests, PasswordErrorCodes.SignInLocked);
        Assert.Equal("900", locked.Headers.GetValues("Retry-After").Single());

        factory.Time.Advance(TimeSpan.FromMinutes(16));
        (await client.PasswordSignInAsync(email)).EnsureSuccessStatusCode();

        await using var scope = factory.Services.CreateAsyncScope();
        await using var db = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create();
        Assert.True(await db.AuditLog.AnyAsync(a => a.Action == "auth.sign_in_locked"));
        Assert.StartsWith("pbkdf2-sha256$1000$", await db.Users.Where(u => u.Email == email).Select(u => u.PasswordHash).SingleAsync());
    }

    [Fact]
    public async Task APlatformAdmin_SetsAPasswordOnce_AndThenSignsInWithIt()
    {
        await using var factory = fixture.CreateFactory();
        var admin = await factory.AdminClientAsync();

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync("/api/me/password", new { newPassword = "admin long password" })).StatusCode);
        var signIn = await (await factory.CreateClient().PasswordSignInAsync(factory.AdminEmail, "admin long password")).Content
            .ReadFromJsonAsync<VerifyOtpResponse>(JsonDefaults.Options);
        Assert.True(signIn!.Me.IsPlatformAdmin);
        // From then on the current password is needed to change it.
        await (await admin.PutAsJsonAsync("/api/me/password", new { newPassword = "another long password" }))
            .AssertValidationErrorAsync("currentPassword", ValidationCodes.NotAllowed);
    }

    [Fact]
    public async Task SignIn_WrongCode_IsRejected_AndCodeIsSingleUse()
    {
        await using var factory = fixture.CreateFactory();
        var client = factory.CreateClient();
        var email = factory.AdminEmail;
        (await client.RequestOtpAsync(email)).EnsureSuccessStatusCode();
        var code = factory.OtpSender.LastCodeFor(email);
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
        var email = factory.AdminEmail;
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
