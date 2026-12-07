using System.Net;
using System.Net.Http.Json;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Features.Admin;
using BaytReel.Core.Features.Auth;
using BaytReel.Core.Features.Members;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Core.Tests;

/// <summary>People join with the agency's code; the platform admin sees, renames and removes them and sets the limit.</summary>
[Collection(ApiCollection.Name)]
public class MemberTests(ApiFixture fixture)
{
    private readonly BaytReelApiFactory _factory = fixture.Factory;

    private static string Url(TestAgency agency) => $"/api/admin/agencies/{agency.Id}/users";

    private static async Task<AgencyUsersResponse> UsersAsync(HttpClient admin, TestAgency agency) =>
        (await admin.GetFromJsonAsync<AgencyUsersResponse>(Url(agency), JsonDefaults.Options))!;

    [Fact]
    public async Task SomeoneWhoJoinsWithTheCode_IsStaff_AndTheAdminSeesThem()
    {
        var agency = await _factory.CreateAgencyAsync();
        var admin = await _factory.AdminClientAsync();

        var teammate = await _factory.AddMemberAsync(agency, "Rana");

        Assert.Equal(HttpStatusCode.OK, (await teammate.GetAsync("/api/agency")).StatusCode);
        var users = await UsersAsync(admin, agency);
        Assert.Null(users.MaxUsers);
        Assert.Equal(2, users.Users.Count);
        Assert.All(users.Users, u => Assert.Equal(MemberRole.Staff, u.Role));
        Assert.Contains(users.Users, u => u.DisplayName == "Rana");
    }

    [Fact]
    public async Task AgencyUsers_CanNeitherSeeNorManageUsers()
    {
        var agency = await _factory.CreateAgencyAsync();
        var owner = Assert.Single((await UsersAsync(await _factory.AdminClientAsync(), agency)).Users);

        await (await agency.Owner.GetAsync(Url(agency))).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await agency.Owner.DeleteAsync($"{Url(agency)}/{owner.Id}")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await agency.Owner.PostAsync($"{Url(agency)}/{owner.Id}/password", null)).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await agency.Owner.PutAsJsonAsync($"{Url(agency)}/limit", new { maxUsers = 50 })).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await agency.Owner.PostAsync($"/api/admin/agencies/{agency.Id}/code", null)).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        // No team endpoints on the agency side, and the admin no longer adds people by email.
        Assert.Equal(HttpStatusCode.NotFound, (await agency.Owner.GetAsync("/api/agency/members")).StatusCode);
        Assert.False((await (await _factory.AdminClientAsync()).PostAsJsonAsync(Url(agency), new { email = TestEmails.Next() })).IsSuccessStatusCode);
    }

    [Fact]
    public async Task Admin_RenamesAndRemovesUsers_FreeingTheirPlace_AndEveryChangeIsAudited()
    {
        var agency = await _factory.CreateAgencyAsync();
        var admin = await _factory.AdminClientAsync();
        var teammate = await _factory.AddMemberAsync(agency);
        var users = await UsersAsync(admin, agency);
        var added = users.Users.Single(u => u.DisplayName == "Teammate");
        var owner = users.Users.Single(u => u.Id != added.Id);

        var renamed = await admin.PutAsJsonAsync($"{Url(agency)}/{added.Id}", new { displayName = " Rana " });
        Assert.Equal("Rana", (await renamed.Content.ReadFromJsonAsync<MemberResponse>(JsonDefaults.Options))!.DisplayName);

        (await admin.DeleteAsync($"{Url(agency)}/{added.Id}")).EnsureSuccessStatusCode();
        await (await teammate.GetAsync("/api/agency")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        // The last one can go too: the agency then waits for someone to join with its code.
        (await admin.DeleteAsync($"{Url(agency)}/{owner.Id}")).EnsureSuccessStatusCode();
        Assert.Empty((await UsersAsync(admin, agency)).Users);

        await using var scope = _factory.Services.CreateAsyncScope();
        await using var db = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create();
        var entries = await db.AuditLog.Where(a => a.AgencyId == agency.Id && a.EntityType == "membership" && a.ByPlatformAdmin).ToListAsync();
        Assert.Equal(["member.removed", "member.removed", "member.updated"], entries.Select(e => e.Action).Order());
    }

    [Fact]
    public async Task TheUserLimit_RefusesTheNextSignUp_AndCantGoBelowTheUsersThereAre()
    {
        var agency = await _factory.CreateAgencyAsync();
        var admin = await _factory.AdminClientAsync();
        await _factory.AddMemberAsync(agency);

        await (await admin.PutAsJsonAsync($"{Url(agency)}/limit", new { maxUsers = 0 })).AssertValidationErrorAsync("maxUsers", ValidationCodes.OutOfRange);
        await (await admin.PutAsJsonAsync($"{Url(agency)}/limit", new { maxUsers = 1 }))
            .AssertProblemAsync(HttpStatusCode.Conflict, MemberErrorCodes.UserLimitBelowUsers);

        var set = await admin.PutAsJsonAsync($"{Url(agency)}/limit", new { maxUsers = 3 });
        Assert.Equal(3, (await set.Content.ReadFromJsonAsync<AgencyUsersResponse>(JsonDefaults.Options))!.MaxUsers);
        await _factory.AddMemberAsync(agency);
        var fourth = TestEmails.Next();
        await (await _factory.CreateClient().SignUpAsync(agency.Code, fourth, "Fourth"))
            .AssertProblemAsync(HttpStatusCode.Conflict, MemberErrorCodes.UserLimitReached);
        // Refused means no account either: they can't sign in.
        await (await _factory.CreateClient().PasswordSignInAsync(fourth)).AssertProblemAsync(HttpStatusCode.BadRequest, PasswordErrorCodes.InvalidCredentials);

        // Removing someone frees a place.
        var users = await UsersAsync(admin, agency);
        (await admin.DeleteAsync($"{Url(agency)}/{users.Users.First(u => u.DisplayName == "Teammate").Id}")).EnsureSuccessStatusCode();
        (await _factory.CreateClient().SignUpAsync(agency.Code, fourth, "Fourth")).EnsureSuccessStatusCode();

        // Without a limit anyone with the code can join again.
        (await admin.PutAsJsonAsync($"{Url(agency)}/limit", new { maxUsers = (int?)null })).EnsureSuccessStatusCode();
        await _factory.AddMemberAsync(agency);
        Assert.Equal(4, (await UsersAsync(admin, agency)).Users.Count);

        await using var scope = _factory.Services.CreateAsyncScope();
        await using var db = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create();
        Assert.Equal(2, await db.AuditLog.CountAsync(a => a.AgencyId == agency.Id && a.Action == "admin.user_limit_set"));
    }

    [Fact]
    public async Task ANewCode_LetsPeopleIn_AndTheOldOneStopsWorking()
    {
        var agency = await _factory.CreateAgencyAsync();
        var admin = await _factory.AdminClientAsync();
        Assert.Matches("^AGEN-[2-9A-HJKMNP-Z]{6}$", agency.Code);

        var replaced = await (await admin.PostAsync($"/api/admin/agencies/{agency.Id}/code", null)).Content.ReadFromJsonAsync<AgencyCodeResponse>(JsonDefaults.Options);
        Assert.NotEqual(agency.Code, replaced!.SignUpCode);

        await (await _factory.CreateClient().SignUpAsync(agency.Code, TestEmails.Next(), "Late"))
            .AssertProblemAsync(HttpStatusCode.BadRequest, PasswordErrorCodes.AgencyCodeInvalid);
        // Typed in lower case with spaces, the new one works.
        (await _factory.CreateClient().SignUpAsync(" " + replaced.SignUpCode.ToLowerInvariant() + " ", TestEmails.Next(), "On time")).EnsureSuccessStatusCode();
        // People already in keep their access.
        Assert.Equal(HttpStatusCode.OK, (await agency.Owner.GetAsync("/api/agency")).StatusCode);
        var listed = (await admin.GetFromJsonAsync<List<AdminAgencyResponse>>("/api/admin/agencies", JsonDefaults.Options))!.Single(a => a.Id == agency.Id);
        Assert.Equal(replaced.SignUpCode, listed.SignUpCode);
    }

    [Fact]
    public async Task AForgottenPassword_GetsATemporaryOne_EndsTheirSessions_AndTheyChangeIt()
    {
        var agency = await _factory.CreateAgencyAsync();
        var admin = await _factory.AdminClientAsync();
        var owner = Assert.Single((await UsersAsync(admin, agency)).Users);

        var reset = await (await admin.PostAsync($"{Url(agency)}/{owner.Id}/password", null)).Content
            .ReadFromJsonAsync<TemporaryPasswordResponse>(JsonDefaults.Options);
        Assert.Equal(12, reset!.TemporaryPassword.Length);
        Assert.Equal(HttpStatusCode.Unauthorized, (await agency.Owner.GetAsync("/api/me")).StatusCode);
        await (await _factory.CreateClient().PasswordSignInAsync(agency.OwnerEmail)).AssertProblemAsync(HttpStatusCode.BadRequest, PasswordErrorCodes.InvalidCredentials);

        var signIn = await (await _factory.CreateClient().PasswordSignInAsync(agency.OwnerEmail, reset.TemporaryPassword)).Content
            .ReadFromJsonAsync<VerifyOtpResponse>(JsonDefaults.Options);
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", signIn!.AccessToken);
        await (await client.PutAsJsonAsync("/api/me/password", new { currentPassword = "wrong", newPassword = "my new long password" }))
            .AssertValidationErrorAsync("currentPassword", ValidationCodes.NotAllowed);
        await (await client.PutAsJsonAsync("/api/me/password", new { currentPassword = reset.TemporaryPassword, newPassword = "short" }))
            .AssertValidationErrorAsync("newPassword", ValidationCodes.TooShort);
        Assert.Equal(HttpStatusCode.NoContent,
            (await client.PutAsJsonAsync("/api/me/password", new { currentPassword = reset.TemporaryPassword, newPassword = "my new long password" })).StatusCode);
        (await _factory.CreateClient().PasswordSignInAsync(agency.OwnerEmail, "my new long password")).EnsureSuccessStatusCode();

        await using var scope = _factory.Services.CreateAsyncScope();
        await using var db = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create();
        Assert.True(await db.AuditLog.AnyAsync(a => a.AgencyId == agency.Id && a.Action == "admin.password_reset" && a.ByPlatformAdmin));
    }

    [Fact]
    public async Task AnotherAgencysUser_AnswersNotFound()
    {
        var mine = await _factory.CreateAgencyAsync();
        var theirs = await _factory.CreateAgencyAsync();
        var admin = await _factory.AdminClientAsync();
        var target = Assert.Single((await UsersAsync(admin, theirs)).Users);

        await (await admin.PutAsJsonAsync($"{Url(mine)}/{target.Id}", new { displayName = "X" })).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await admin.DeleteAsync($"{Url(mine)}/{target.Id}")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await admin.PostAsync($"{Url(mine)}/{target.Id}/password", null)).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await admin.GetAsync($"/api/admin/agencies/{Guid.NewGuid()}/users")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await admin.PostAsync($"/api/admin/agencies/{Guid.NewGuid()}/code", null)).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }
}
