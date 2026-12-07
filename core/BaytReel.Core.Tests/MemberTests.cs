using System.Net;
using System.Net.Http.Json;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Features.Members;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Core.Tests;

/// <summary>Only the platform admin manages an agency's users; every user is staff.</summary>
[Collection(ApiCollection.Name)]
public class MemberTests(ApiFixture fixture)
{
    private readonly BaytReelApiFactory _factory = fixture.Factory;

    private static string Url(TestAgency agency) => $"/api/admin/agencies/{agency.Id}/users";

    private static async Task<AgencyUsersResponse> UsersAsync(HttpClient admin, TestAgency agency) =>
        (await admin.GetFromJsonAsync<AgencyUsersResponse>(Url(agency), JsonDefaults.Options))!;

    [Fact]
    public async Task Admin_AddsAUser_WhoIsStaff_AndCanUseTheAgency()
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
    public async Task AddingTheSameUserTwice_IsAConflict_AndABadEmailIsRefused()
    {
        var agency = await _factory.CreateAgencyAsync();
        var admin = await _factory.AdminClientAsync();
        var request = new { email = TestEmails.Next() };

        (await admin.PostAsJsonAsync(Url(agency), request)).EnsureSuccessStatusCode();
        await (await admin.PostAsJsonAsync(Url(agency), request)).AssertProblemAsync(HttpStatusCode.Conflict, MemberErrorCodes.AlreadyMember);
        await (await admin.PostAsJsonAsync(Url(agency), new { email = "nope" })).AssertValidationErrorAsync("email", ValidationCodes.InvalidEmail);
    }

    [Fact]
    public async Task AgencyUsers_CanNeitherSeeNorManageUsers()
    {
        var agency = await _factory.CreateAgencyAsync();
        var users = await UsersAsync(await _factory.AdminClientAsync(), agency);
        var owner = Assert.Single(users.Users);

        await (await agency.Owner.GetAsync(Url(agency))).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await agency.Owner.PostAsJsonAsync(Url(agency), new { email = TestEmails.Next() })).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await agency.Owner.DeleteAsync($"{Url(agency)}/{owner.Id}")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await agency.Owner.PutAsJsonAsync($"{Url(agency)}/limit", new { maxUsers = 50 })).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        // The old team endpoints are gone.
        Assert.Equal(HttpStatusCode.NotFound, (await agency.Owner.GetAsync("/api/agency/members")).StatusCode);
    }

    [Fact]
    public async Task Admin_RenamesAndRemovesUsers_ButNotTheLastOne_AndEveryChangeIsAudited()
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
        await (await admin.DeleteAsync($"{Url(agency)}/{owner.Id}")).AssertProblemAsync(HttpStatusCode.Conflict, MemberErrorCodes.LastMember);

        await using var scope = _factory.Services.CreateAsyncScope();
        await using var db = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create();
        var entries = await db.AuditLog.Where(a => a.AgencyId == agency.Id && a.EntityType == "membership").ToListAsync();
        Assert.Equal(["member.added", "member.removed", "member.updated"], entries.Select(e => e.Action).Order());
        Assert.All(entries, e => Assert.True(e.ByPlatformAdmin));
    }

    [Fact]
    public async Task TheUserLimit_StopsTheNextUser_AndCantGoBelowTheUsersThereAre()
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
        await (await admin.PostAsJsonAsync(Url(agency), new { email = TestEmails.Next() }))
            .AssertProblemAsync(HttpStatusCode.Conflict, MemberErrorCodes.UserLimitReached);

        // Without a limit anyone can be added again.
        (await admin.PutAsJsonAsync($"{Url(agency)}/limit", new { maxUsers = (int?)null })).EnsureSuccessStatusCode();
        (await admin.PostAsJsonAsync(Url(agency), new { email = TestEmails.Next() })).EnsureSuccessStatusCode();
        Assert.Equal(4, (await UsersAsync(admin, agency)).Users.Count);

        await using var scope = _factory.Services.CreateAsyncScope();
        await using var db = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create();
        Assert.Equal(2, await db.AuditLog.CountAsync(a => a.AgencyId == agency.Id && a.Action == "admin.user_limit_set"));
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
        await (await admin.GetAsync($"/api/admin/agencies/{Guid.NewGuid()}/users")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }
}
