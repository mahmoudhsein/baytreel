using System.Net;
using System.Net.Http.Json;
using BaytReel.Core.Common;
using BaytReel.Core.Features.Members;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Tests.Infrastructure;

namespace BaytReel.Core.Tests;

[Collection(ApiCollection.Name)]
public class MemberTests(ApiFixture fixture)
{
    private readonly BaytReelApiFactory _factory = fixture.Factory;

    [Fact]
    public async Task Owner_AddsMember_WhoCanThenUseTheAgency()
    {
        var agency = await _factory.CreateAgencyAsync();

        var manager = await _factory.AddMemberAsync(agency, MemberRole.Manager);

        Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync("/api/agency")).StatusCode);
        var members = await agency.Owner.GetFromJsonAsync<List<MemberResponse>>("/api/agency/members", JsonDefaults.Options);
        Assert.Equal(2, members!.Count);
        Assert.Contains(members, m => m.Role == MemberRole.Manager && m.DisplayName == "Manager");
    }

    [Fact]
    public async Task AddMember_Twice_IsAConflict()
    {
        var agency = await _factory.CreateAgencyAsync();
        var phone = TestPhones.Next();
        var request = new { phoneNumber = phone, role = "agent" };

        (await agency.Owner.PostAsJsonAsync("/api/agency/members", request)).EnsureSuccessStatusCode();
        var second = await agency.Owner.PostAsJsonAsync("/api/agency/members", request);

        await second.AssertProblemAsync(HttpStatusCode.Conflict, MemberErrorCodes.AlreadyMember);
    }

    [Fact]
    public async Task AddMember_RejectsUnknownRole()
    {
        var agency = await _factory.CreateAgencyAsync();

        var response = await agency.Owner.PostAsJsonAsync("/api/agency/members", new { phoneNumber = TestPhones.Next(), role = "boss" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Manager_CannotAddMembers()
    {
        var agency = await _factory.CreateAgencyAsync();
        var manager = await _factory.AddMemberAsync(agency, MemberRole.Manager);

        var response = await manager.PostAsJsonAsync("/api/agency/members", new { phoneNumber = TestPhones.Next(), role = "agent" });

        await response.AssertProblemAsync(HttpStatusCode.Forbidden, ErrorCodes.Forbidden);
    }

    [Fact]
    public async Task LastOwner_CannotBeRemovedOrDemoted()
    {
        var agency = await _factory.CreateAgencyAsync();
        var members = await agency.Owner.GetFromJsonAsync<List<MemberResponse>>("/api/agency/members", JsonDefaults.Options);
        var owner = Assert.Single(members!);

        await (await agency.Owner.DeleteAsync($"/api/agency/members/{owner.Id}")).AssertProblemAsync(HttpStatusCode.Conflict, MemberErrorCodes.LastOwner);
        await (await agency.Owner.PutAsJsonAsync($"/api/agency/members/{owner.Id}", new { role = "agent" })).AssertProblemAsync(HttpStatusCode.Conflict, MemberErrorCodes.LastOwner);
    }

    [Fact]
    public async Task AnotherAgencysMember_AnswersNotFound()
    {
        var mine = await _factory.CreateAgencyAsync();
        var theirs = await _factory.CreateAgencyAsync();
        await _factory.AddMemberAsync(theirs, MemberRole.Agent);
        var theirMembers = await theirs.Owner.GetFromJsonAsync<List<MemberResponse>>("/api/agency/members", JsonDefaults.Options);
        var target = theirMembers!.First(m => m.Role == MemberRole.Agent);

        await (await mine.Owner.PutAsJsonAsync($"/api/agency/members/{target.Id}", new { role = "owner" })).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await mine.Owner.DeleteAsync($"/api/agency/members/{target.Id}")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);

        var after = await theirs.Owner.GetFromJsonAsync<List<MemberResponse>>("/api/agency/members", JsonDefaults.Options);
        Assert.Equal(MemberRole.Agent, after!.Single(m => m.Id == target.Id).Role);
    }

    [Fact]
    public async Task RemovedMember_LosesAccess()
    {
        var agency = await _factory.CreateAgencyAsync();
        var agent = await _factory.AddMemberAsync(agency, MemberRole.Agent);
        var members = await agency.Owner.GetFromJsonAsync<List<MemberResponse>>("/api/agency/members", JsonDefaults.Options);

        (await agency.Owner.DeleteAsync($"/api/agency/members/{members!.Single(m => m.Role == MemberRole.Agent).Id}")).EnsureSuccessStatusCode();

        await (await agent.GetAsync("/api/agency")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }
}
