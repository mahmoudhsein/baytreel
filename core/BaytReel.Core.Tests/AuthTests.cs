using System.Net;
using System.Net.Http.Json;
using BaytReel.Core.Common;
using BaytReel.Core.Features.Auth;
using BaytReel.Core.Tests.Infrastructure;

namespace BaytReel.Core.Tests;

[Collection(ApiCollection.Name)]
public class AuthTests(ApiFixture fixture)
{
    private readonly BaytReelApiFactory _factory = fixture.Factory;

    [Fact]
    public async Task RequestOtp_RejectsInvalidPhoneNumber()
    {
        var response = await _factory.CreateClient().RequestOtpAsync("123");

        await response.AssertValidationErrorAsync("phoneNumber", ValidationCodes.InvalidPhone);
    }

    [Fact]
    public async Task RequestOtp_AcceptsLebaneseNumberWithoutCountryCode()
    {
        var phone = TestPhones.Next();

        var response = await _factory.CreateClient().RequestOtpAsync(phone["+961".Length..]);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<RequestOtpResponse>();
        Assert.Equal(phone, body!.PhoneNumber);
        Assert.Equal(300, body.ExpiresInSeconds);
    }

    [Fact]
    public async Task SignIn_NewUser_HasNoAgencies()
    {
        var client = _factory.CreateClient();
        var phone = TestPhones.Next();

        var signIn = await client.SignInAsync(_factory, phone);

        Assert.Equal(phone, signIn.Me.PhoneNumber);
        Assert.Empty(signIn.Me.Agencies);
        Assert.False(signIn.Me.IsPlatformAdmin);
    }

    [Fact]
    public async Task SignIn_WrongCode_IsRejected_AndCodeIsSingleUse()
    {
        var client = _factory.CreateClient();
        var phone = TestPhones.Next();
        (await client.RequestOtpAsync(phone)).EnsureSuccessStatusCode();
        var code = _factory.OtpSender.LastCodeFor(phone);
        var wrong = code == "000000" ? "111111" : "000000";

        await (await client.VerifyOtpAsync(phone, wrong)).AssertProblemAsync(HttpStatusCode.BadRequest, AuthErrorCodes.OtpInvalid);
        Assert.Equal(HttpStatusCode.OK, (await client.VerifyOtpAsync(phone, code)).StatusCode);
        await (await client.VerifyOtpAsync(phone, code)).AssertProblemAsync(HttpStatusCode.BadRequest, AuthErrorCodes.OtpInvalid);
    }

    [Fact]
    public async Task SignIn_ExpiredCode_IsRejected()
    {
        await using var factory = fixture.CreateFactory();
        var client = factory.CreateClient();
        var phone = TestPhones.Next();
        (await client.RequestOtpAsync(phone)).EnsureSuccessStatusCode();

        factory.Time.Advance(TimeSpan.FromMinutes(6));

        await (await client.VerifyOtpAsync(phone, factory.OtpSender.LastCodeFor(phone)))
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
        Assert.Equal(Tenancy.MemberRole.Owner, only.Role);
    }
}
