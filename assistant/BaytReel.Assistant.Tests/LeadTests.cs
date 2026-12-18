using System.Net;
using System.Net.Http.Json;
using BaytReel.Assistant.Leads;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Products;
using BaytReel.Core.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Assistant.Tests;

[Collection(AssistantCollection.Name)]
public sealed class LeadTests(ApiFixture fixture)
{
    private readonly BaytReelApiFactory _factory = fixture.Factory;

    private static async Task<LeadResponse> ReadAsync(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<LeadResponse>(JsonDefaults.Options))!;
    }

    [Fact]
    public async Task TheLeadBook_IsEmptyForANewAssistantAgency()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);

        var overview = await agency.Owner.GetFromJsonAsync<LeadsOverview>("/api/assistant/leads", JsonDefaults.Options);

        Assert.Empty(overview!.Items);
        Assert.Equal(new LeadCounts(0, 0, 0), overview.Counts);
    }

    [Fact]
    public async Task TheLeadBook_AnswersNotFound_ForAnAgencyWithoutAssistant()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);

        await (await agency.Owner.GetAsync("/api/assistant/leads")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }

    [Fact]
    public async Task ALeadWithNoNamePhoneOrMessage_IsRefused_OnCreateAndUpdate()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);

        var refused = await agency.Owner.PostAsJsonAsync("/api/assistant/leads", new { channel = "call", name = "  ", message = " " });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains(LeadErrorCodes.LeadEmpty, await refused.Content.ReadAsStringAsync());
        Assert.Empty((await agency.Owner.GetFromJsonAsync<LeadsOverview>("/api/assistant/leads", JsonDefaults.Options))!.Items);

        var created = await ReadAsync(await agency.Owner.PostAsJsonAsync("/api/assistant/leads", new { phone = "03 123 456" }));
        var cleared = await agency.Owner.PutAsJsonAsync($"/api/assistant/leads/{created.Id}", new { channel = "call" });
        Assert.Equal(HttpStatusCode.BadRequest, cleared.StatusCode);
    }

    [Fact]
    public async Task ALead_IsLogged_Followed_AndClosed_WithAnAuditTrail()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var created = await ReadAsync(await agency.Owner.PostAsJsonAsync(
            "/api/assistant/leads", new { name = "Nadine", phone = "03 123 456", channel = "whatsapp", message = "badde chi 3 bedroom bel Achrafieh" }));
        Assert.Equal((1, "Nadine", "+9613123456", LeadChannel.Whatsapp, LeadStatus.New), (created.Number, created.Name, created.Phone, created.Channel, created.Status));
        Assert.Equal([(MessageSide.Lead, "badde chi 3 bedroom bel Achrafieh")], created.Messages.Select(m => (m.Side, m.Text)));

        var second = await ReadAsync(await agency.Owner.PostAsJsonAsync("/api/assistant/leads", new { name = "Second" }));
        Assert.Equal((2, LeadChannel.Other), (second.Number, second.Channel));

        _factory.Time.Advance(TimeSpan.FromMilliseconds(5));
        var answered = await ReadAsync(await agency.Owner.PostAsJsonAsync($"/api/assistant/leads/{created.Id}/messages", new { side = "team", text = "We have 2 in Achrafieh." }));
        Assert.Equal([MessageSide.Lead, MessageSide.Team], answered.Messages.Select(m => m.Side));

        var waiting = await ReadAsync(await agency.Owner.PostAsJsonAsync($"/api/assistant/leads/{created.Id}/status", new { status = "waiting" }));
        Assert.Equal(LeadStatus.Waiting, waiting.Status);
        var edited = await ReadAsync(await agency.Owner.PutAsJsonAsync(
            $"/api/assistant/leads/{created.Id}", new { name = "Nadine K.", phone = "+96103123456", channel = "call", note = "Visit on Saturday" }));
        Assert.Equal(("Nadine K.", "Visit on Saturday", LeadChannel.Call), (edited.Name, edited.Note, edited.Channel));

        var list = await agency.Owner.GetFromJsonAsync<LeadsOverview>("/api/assistant/leads", JsonDefaults.Options);
        Assert.Equal(new LeadCounts(1, 1, 0), list!.Counts);
        Assert.Equal("We have 2 in Achrafieh.", list.Items.Single(i => i.Id == created.Id).LastMessage);

        await ReadAsync(await agency.Owner.PostAsJsonAsync($"/api/assistant/leads/{created.Id}/status", new { status = "closed" }));
        await (await agency.Owner.PostAsJsonAsync($"/api/assistant/leads/{created.Id}/messages", new { side = "lead", text = "hello again" }))
            .AssertProblemAsync(HttpStatusCode.Conflict, LeadErrorCodes.LeadClosed);
        var reopened = await ReadAsync(await agency.Owner.PostAsJsonAsync($"/api/assistant/leads/{created.Id}/status", new { status = "waiting" }));
        Assert.Equal(LeadStatus.Waiting, reopened.Status);

        await using var scope = _factory.Services.CreateAsyncScope();
        await using var db = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create();
        var actions = await db.AuditLog.Where(a => a.AgencyId == agency.Id && a.EntityType == "lead" && a.EntityId == created.Id.ToString()).Select(a => a.Action).ToListAsync();
        Assert.Equal(
            ["assistant.lead_closed", "assistant.lead_created", "assistant.lead_status_changed", "assistant.lead_status_changed", "assistant.lead_updated"],
            actions.Order());
    }

    [Fact]
    public async Task BadInput_IsRefused_WithCodes()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var created = await ReadAsync(await agency.Owner.PostAsJsonAsync("/api/assistant/leads", new { name = "A" }));

        Assert.Equal(HttpStatusCode.BadRequest, (await agency.Owner.PostAsJsonAsync("/api/assistant/leads", new { phone = "abc" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await agency.Owner.PostAsJsonAsync($"/api/assistant/leads/{created.Id}/messages", new { side = "lead", text = "  " })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await agency.Owner.PostAsJsonAsync($"/api/assistant/leads/{created.Id}/messages", new { text = "hi" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await agency.Owner.PostAsJsonAsync($"/api/assistant/leads/{created.Id}/status", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await agency.Owner.PostAsJsonAsync("/api/assistant/leads", new { name = new string('x', 121) })).StatusCode);
    }

    [Fact]
    public async Task AnotherAgency_GetsNotFound_ForALead()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var other = await _factory.CreateAgencyAsync(Product.Assistant);
        var created = await ReadAsync(await agency.Owner.PostAsJsonAsync("/api/assistant/leads", new { name = "Georges", message = "price?" }));

        await (await other.Owner.GetAsync($"/api/assistant/leads/{created.Id}")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await other.Owner.PutAsJsonAsync($"/api/assistant/leads/{created.Id}", new { name = "x" })).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await other.Owner.PostAsJsonAsync($"/api/assistant/leads/{created.Id}/messages", new { side = "team", text = "x" })).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await other.Owner.PostAsJsonAsync($"/api/assistant/leads/{created.Id}/status", new { status = "closed" })).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        Assert.Empty((await other.Owner.GetFromJsonAsync<LeadsOverview>("/api/assistant/leads", JsonDefaults.Options))!.Items);
    }
}
