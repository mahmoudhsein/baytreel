using System.Net;
using System.Net.Http.Json;
using BaytReel.Assistant.Data;
using BaytReel.Assistant.Leads;
using BaytReel.Assistant.Settings;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Products;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Assistant.Tests;

[Collection(AssistantCollection.Name)]
public sealed class OwnerAndSettingsTests(ApiFixture fixture)
{
    private readonly BaytReelApiFactory _factory = fixture.Factory;

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<T>(JsonDefaults.Options))!;
    }

    private static async Task<Guid> MeAsync(TestAgency agency) =>
        (await ReadAsync<List<TeamMember>>(await agency.Owner.GetAsync("/api/assistant/team"))).Single().UserId;

    [Fact]
    public async Task TheTeam_ListsThePeopleOfTheAgency_Only()
    {
        var one = await _factory.CreateAgencyAsync(Product.Assistant);
        await _factory.CreateAgencyAsync(Product.Assistant);

        var team = await ReadAsync<List<TeamMember>>(await one.Owner.GetAsync("/api/assistant/team"));

        Assert.Single(team);
    }

    [Fact]
    public async Task ALead_CanBeFollowedUpByAConsultantFromTheProfile_AndAFollowUpDay_AndTheListHasNoTodayBox()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        (await agency.Owner.PutAsJsonAsync("/api/agency/profile", new { agents = new[] { new { code = "AB", name = "Ali", phone = "+9613111222" } } })).EnsureSuccessStatusCode();
        var lead = await ReadAsync<LeadResponse>(await agency.Owner.PostAsJsonAsync("/api/assistant/leads", new { name = "Nadine" }));
        Assert.Null(lead.OwnerAgentCode);

        // Sending the lead to a consultant by hand (a call lead, no REF) makes them the owner; saving the details keeps them.
        var sent = await ReadAsync<LeadResponse>(await agency.Owner.PostAsJsonAsync(
            $"/api/assistant/leads/{lead.Id}/agent", new { code = "ab", note = "Call before noon" }));
        Assert.Equal("AB", sent.OwnerAgentCode);
        var updated = await ReadAsync<LeadResponse>(await agency.Owner.PutAsJsonAsync(
            $"/api/assistant/leads/{lead.Id}", new { name = "Nadine", followUpOn = "2026-01-10" }));
        Assert.Equal("AB", updated.OwnerAgentCode);
        Assert.Equal(new DateOnly(2026, 1, 10), updated.FollowUpOn);
        await (await agency.Owner.PostAsJsonAsync($"/api/assistant/leads/{lead.Id}/agent", new { code = "AB", note = new string('x', 201) }))
            .AssertValidationErrorAsync("note", ValidationCodes.TooLong);

        var raw = await agency.Owner.GetStringAsync("/api/assistant/leads");
        Assert.Contains("\"ownerName\":\"Ali\"", raw);
        Assert.DoesNotContain("\"today\"", raw);
        Assert.DoesNotContain("\"mine\"", raw);
        Assert.DoesNotContain("\"due\"", raw);
        Assert.DoesNotContain("\"stale\"", raw);
    }

    [Fact]
    public async Task AConsultant_NotOnTheAgencyProfile_IsRefused()
    {
        var one = await _factory.CreateAgencyAsync(Product.Assistant);
        var two = await _factory.CreateAgencyAsync(Product.Assistant);
        (await two.Owner.PutAsJsonAsync("/api/agency/profile", new { agents = new[] { new { code = "ZZ", name = "Zed", phone = "+9613111222" } } })).EnsureSuccessStatusCode();
        var lead = await ReadAsync<LeadResponse>(await one.Owner.PostAsJsonAsync("/api/assistant/leads", new { name = "A" }));

        var response = await one.Owner.PostAsJsonAsync($"/api/assistant/leads/{lead.Id}/agent", new { code = "ZZ" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Settings_AreSaved_Audited_AndKeptPerAgency()
    {
        var one = await _factory.CreateAgencyAsync(Product.Assistant);
        var two = await _factory.CreateAgencyAsync(Product.Assistant);
        var me = await MeAsync(one);
        var raw = await one.Owner.GetStringAsync("/api/assistant/settings");
        Assert.DoesNotContain("replyLanguage", raw);
        Assert.DoesNotContain("autoReply", raw);

        var saved = await ReadAsync<SettingsResponse>(await one.Owner.PutAsJsonAsync("/api/assistant/settings", new
        {
            greeting = "Hello!",
            roundRobin = true,
            areaRules = new[] { new { area = "Achrafieh", userId = me } },
        }));

        Assert.Equal(("Hello!", true), (saved.Greeting, saved.RoundRobin));
        Assert.Null((await ReadAsync<SettingsResponse>(await two.Owner.GetAsync("/api/assistant/settings"))).Greeting);
        await using var scope = _factory.Services.CreateAsyncScope();
        await using var db = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create();
        Assert.Contains("assistant.settings_updated", await db.AuditLog.Where(a => a.AgencyId == one.Id).Select(a => a.Action).ToListAsync());
    }

    [Fact]
    public async Task BadSettings_AreRefused()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);

        Assert.Equal(HttpStatusCode.BadRequest, (await agency.Owner.PutAsJsonAsync("/api/assistant/settings", new { areaRules = new[] { new { area = "Achrafieh", userId = Guid.NewGuid() } } })).StatusCode);
    }

    [Fact]
    public async Task Settings_AnswerNotFound_ForAnAgencyWithoutAssistant()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);

        await (await agency.Owner.GetAsync("/api/assistant/settings")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }

    [Theory]
    [InlineData("CD143282", "CD")]
    [InlineData("cd-1432", "CD")]
    [InlineData("CDX1432", null)]
    [InlineData("AB12345", null)]
    public void TheAgentCode_IsTheStartOfTheRef_WhenTheAgentIsListed(string reference, string? expected) =>
        Assert.Equal(expected, BaytReel.Core.Features.Agencies.AgentRef.CodeOf(reference, ["CD", "RH"]));

    [Fact]
    public void ExtraRouting_IsOffForNow_SoOnlyTheRefAgentGetsALead() => Assert.False(LeadRouter.ExtraRouting);
}
