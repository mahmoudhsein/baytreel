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
    public async Task ALead_GetsItsCreatorAsOwner_AndAFollowUpDay_AndTheTodayBoxCountsIt()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var me = await MeAsync(agency);
        var lead = await ReadAsync<LeadResponse>(await agency.Owner.PostAsJsonAsync("/api/assistant/leads", new { name = "Nadine" }));
        Assert.Equal(me, lead.OwnerUserId);

        var updated = await ReadAsync<LeadResponse>(await agency.Owner.PutAsJsonAsync(
            $"/api/assistant/leads/{lead.Id}", new { name = "Nadine", ownerUserId = me, followUpOn = "2026-01-10" }));
        Assert.Equal(new DateOnly(2026, 1, 10), updated.FollowUpOn);

        var overview = await ReadAsync<LeadsOverview>(await agency.Owner.GetAsync("/api/assistant/leads?today=2026-01-10"));
        Assert.Equal(new TodayCounts(1, 0, 1), overview.Today);
        Assert.Equal((true, true), (overview.Items.Single().Mine, overview.Items.Single().Due));
        var before = await ReadAsync<LeadsOverview>(await agency.Owner.GetAsync("/api/assistant/leads?today=2026-01-09"));
        Assert.Equal(0, before.Today.Due);
        Assert.Equal(HttpStatusCode.BadRequest, (await agency.Owner.GetAsync("/api/assistant/leads?today=tomorrow")).StatusCode);
    }

    [Fact]
    public async Task AnOwner_FromAnotherAgency_IsRefused()
    {
        var one = await _factory.CreateAgencyAsync(Product.Assistant);
        var two = await _factory.CreateAgencyAsync(Product.Assistant);
        var stranger = await MeAsync(two);
        var lead = await ReadAsync<LeadResponse>(await one.Owner.PostAsJsonAsync("/api/assistant/leads", new { name = "A" }));

        var response = await one.Owner.PutAsJsonAsync($"/api/assistant/leads/{lead.Id}", new { name = "A", ownerUserId = stranger });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Settings_AreSaved_Audited_AndKeptPerAgency()
    {
        var one = await _factory.CreateAgencyAsync(Product.Assistant);
        var two = await _factory.CreateAgencyAsync(Product.Assistant);
        var me = await MeAsync(one);
        var defaults = await ReadAsync<SettingsResponse>(await one.Owner.GetAsync("/api/assistant/settings"));
        Assert.Equal(("auto", false), (defaults.ReplyLanguage, defaults.AutoReply));

        var saved = await ReadAsync<SettingsResponse>(await one.Owner.PutAsJsonAsync("/api/assistant/settings", new
        {
            greeting = "Hello!",
            signoff = "— Team",
            replyLanguage = "ar",
            autoReply = true,
            roundRobin = true,
            officeHours = new[] { new { day = "mon", open = "09:00", close = "17:00" } },
            agentCodes = new Dictionary<string, Guid> { ["ab"] = me },
            areaRules = new[] { new { area = "Achrafieh", userId = me } },
        }));

        Assert.Equal(("Hello!", "ar", true, true), (saved.Greeting, saved.ReplyLanguage, saved.AutoReply, saved.RoundRobin));
        Assert.Equal(me, saved.AgentCodes["AB"]);
        Assert.Equal("auto", (await ReadAsync<SettingsResponse>(await two.Owner.GetAsync("/api/assistant/settings"))).ReplyLanguage);
        await using var scope = _factory.Services.CreateAsyncScope();
        await using var db = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create();
        Assert.Contains("assistant.settings_updated", await db.AuditLog.Where(a => a.AgencyId == one.Id).Select(a => a.Action).ToListAsync());
    }

    [Fact]
    public async Task BadSettings_AreRefused()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);

        Assert.Equal(HttpStatusCode.BadRequest, (await agency.Owner.PutAsJsonAsync("/api/assistant/settings", new { replyLanguage = "fr" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await agency.Owner.PutAsJsonAsync("/api/assistant/settings", new { officeHours = new[] { new { day = "mon", open = "18:00", close = "09:00" } } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await agency.Owner.PutAsJsonAsync("/api/assistant/settings", new { agentCodes = new Dictionary<string, Guid> { ["AB"] = Guid.NewGuid() } })).StatusCode);
    }

    [Fact]
    public async Task Settings_AnswerNotFound_ForAnAgencyWithoutAssistant()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);

        await (await agency.Owner.GetAsync("/api/assistant/settings")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }

    [Fact]
    public void TheOffice_IsOpenInItsHours_AndAlwaysOpenWithNoHours()
    {
        var hours = new AssistantSettings { TimeZone = "UTC" };
        Assert.True(SettingsStore.IsOpen(hours, new DateTimeOffset(2026, 1, 12, 3, 0, 0, TimeSpan.Zero)));
        hours.OfficeHoursJson = "[{\"day\":\"mon\",\"open\":\"09:00\",\"close\":\"17:00\"}]";

        Assert.True(SettingsStore.IsOpen(hours, new DateTimeOffset(2026, 1, 12, 10, 0, 0, TimeSpan.Zero)));
        Assert.False(SettingsStore.IsOpen(hours, new DateTimeOffset(2026, 1, 12, 18, 0, 0, TimeSpan.Zero)));
        Assert.False(SettingsStore.IsOpen(hours, new DateTimeOffset(2026, 1, 13, 10, 0, 0, TimeSpan.Zero)));
    }

    [Theory]
    [InlineData(@"^(?<agent>[A-Z]{2})\d{3,}$", "CD143282", "CD")]
    [InlineData(@"^(?<agent>[A-Z]{2})\d{3,}$", "nope", null)]
    [InlineData(@"^[A-Z]{2}\d{3,}$", "CD143282", null)]
    [InlineData(null, "CD143282", null)]
    public void TheAgentCode_ComesFromTheRefPattern(string? pattern, string reference, string? expected) =>
        Assert.Equal(expected, LeadRouter.AgentCode(pattern, reference));

    [Fact]
    public void ExtraRouting_IsOffForNow_SoOnlyTheRefAgentGetsALead() => Assert.False(LeadRouter.ExtraRouting);
}
