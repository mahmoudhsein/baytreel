using System.Net;
using System.Net.Http.Json;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Products;
using BaytReel.Core.Sources;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Tests.Infrastructure;
using BaytReel.Fix.Engagements;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Fix.Tests;

[Collection(FixCollection.Name)]
public sealed class EngagementTests(ApiFixture fixture)
{
    private readonly BaytReelApiFactory _factory = fixture.Factory;

    [Theory]
    [InlineData(0, 500, 0)]
    [InlineData(200, 500, 300)]
    [InlineData(800, 1200, 1200)]
    [InlineData(1000, 1500, 1500)]
    [InlineData(8595, 7660, 7657)]
    public void TheQuote_AddsUpTheBands_WithAMinimum_RoundedUp(int listings, int price, decimal subtotal)
    {
        var quote = FixPricing.Quote(listings, new FixPricingOptions());
        Assert.Equal((price, subtotal), (quote.PriceUsd, quote.SubtotalUsd));
        Assert.Equal(listings, quote.Lines.Sum(l => l.Listings));
    }

    [Fact]
    public void TheQuote_NeverDrops_WhenTheCountCrossesABand()
    {
        var options = new FixPricingOptions { MinimumUsd = 0, RoundToUsd = 1 };
        var prices = Enumerable.Range(990, 20).Select(n => FixPricing.Quote(n, options).PriceUsd).ToList();
        Assert.Equal(prices.Order(), prices);
        var custom = new FixPricingOptions { Bands = [new() { UpTo = null, PerListingUsd = 2m }], MinimumUsd = 0 };
        Assert.Equal(1000, FixPricing.Quote(500, custom).PriceUsd);
    }

    private static string Base(Guid agencyId) => $"/api/admin/agencies/{agencyId}/fix";

    private static async Task<AdminFixResponse> ReadAsync(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<AdminFixResponse>(JsonDefaults.Options))!;
    }

    [Fact]
    public async Task AnAdmin_QuotesAgreesEditsAndCloses_AndTheAgencySeesWhereTheCleanupStands()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var agent = await _factory.AddMemberAsync(agency);
        await _factory.SeedFixAsync(agency.Id, "EN1001");
        await _factory.SeedFixAsync(agency.Id, "EN1002");
        var admin = await _factory.AdminClientAsync();

        Assert.Null((await agency.Owner.GetFromJsonAsync<EngagementOverview>("/api/fix/engagement", JsonDefaults.Options))!.Current);
        var before = await ReadAsync(await admin.GetAsync(Base(agency.Id)));
        Assert.Equal((2, 500), (before.ActiveListings, before.Quote.PriceUsd));
        Assert.Null(before.Current);

        await (await admin.PostAsJsonAsync($"{Base(agency.Id)}/engagements", new { scope = " ", agreedPriceUsd = 400 }))
            .AssertValidationErrorAsync("scope", ValidationCodes.Required);
        await (await admin.PostAsJsonAsync($"{Base(agency.Id)}/engagements", new { scope = "Full cleanup", agreedPriceUsd = -1 }))
            .AssertValidationErrorAsync("agreedPriceUsd", ValidationCodes.OutOfRange);

        var agreed = await ReadAsync(await admin.PostAsJsonAsync($"{Base(agency.Id)}/engagements",
            new { scope = " Full cleanup ", agreedPriceUsd = 450, includesReRun = true, notes = "Pilot discount" }));
        var current = agreed.Current!;
        Assert.Equal((EngagementStatus.Agreed, "Full cleanup", 2, 500, 450, true), (current.Status, current.Scope, current.Listings, current.QuotedPriceUsd!.Value, current.AgreedPriceUsd!.Value, current.IncludesReRun));
        // No complete sync or AI review yet: the cleanup is at its first step.
        Assert.Equal([StageState.Now, StageState.Todo, StageState.Todo, StageState.Todo, StageState.Todo], current.Stages.Select(s => s.State));
        await (await admin.PostAsJsonAsync($"{Base(agency.Id)}/engagements", new { scope = "Again", agreedPriceUsd = 1 }))
            .AssertProblemAsync(HttpStatusCode.Conflict, EngagementErrorCodes.EngagementOpen);

        var asOwner = (await agency.Owner.GetFromJsonAsync<EngagementOverview>("/api/fix/engagement", JsonDefaults.Options))!.Current!;
        // Money is a financial matter: no agency user gets the price, the quote or the notes.
        Assert.Equal(("Full cleanup", null, null, null), (asOwner.Scope, asOwner.AgreedPriceUsd, asOwner.QuotedPriceUsd, asOwner.Notes));
        var asTeammate = (await agent.GetFromJsonAsync<EngagementOverview>("/api/fix/engagement", JsonDefaults.Options))!.Current!;
        Assert.Equal(("Full cleanup", null, null, null), (asTeammate.Scope, asTeammate.AgreedPriceUsd, asTeammate.QuotedPriceUsd, asTeammate.Notes));
        var raw = await agent.GetStringAsync("/api/fix/engagement");
        Assert.DoesNotContain("450", raw);
        Assert.DoesNotContain("Pilot discount", raw);

        // A complete sync finishes the run; with findings still open, the review is the current step.
        await using (var seed = _factory.Services.CreateAsyncScope())
        {
            seed.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agency.Id);
            var core = seed.ServiceProvider.GetRequiredService<CoreDbContext>();
            var sourceId = await core.ListingSources.Select(x => x.Id).FirstAsync();
            core.SyncRuns.Add(new SyncRun { Id = Guid.NewGuid(), SourceId = sourceId, StartedAt = DateTimeOffset.UtcNow, FinishedAt = DateTimeOffset.UtcNow, Status = SyncRunStatus.Complete, Found = 2 });
            await core.SaveChangesAsync();
        }

        var stages = (await agent.GetFromJsonAsync<EngagementOverview>("/api/fix/engagement", JsonDefaults.Options))!.Current!.Stages;
        Assert.Equal([StageState.Done, StageState.Now, StageState.Todo, StageState.Todo, StageState.Todo], stages.Select(s => s.State));

        var edited = await ReadAsync(await admin.PutAsJsonAsync($"{Base(agency.Id)}/engagements/{current.Id}",
            new { scope = "Sale listings only", agreedPriceUsd = 400 }));
        Assert.Equal(("Sale listings only", 400, false), (edited.Current!.Scope, edited.Current.AgreedPriceUsd!.Value, edited.Current.IncludesReRun));

        var closed = await ReadAsync(await admin.PostAsJsonAsync($"{Base(agency.Id)}/engagements/{current.Id}/close", new { }));
        Assert.Null(closed.Current);
        var past = Assert.Single(closed.Past);
        Assert.Equal(EngagementStatus.Closed, past.Status);
        Assert.Equal(2, past.ClosingReport!.Totals.ListingsChecked);
        Assert.All(past.Stages, s => Assert.Equal(StageState.Done, s.State));
        await (await admin.PutAsJsonAsync($"{Base(agency.Id)}/engagements/{current.Id}", new { scope = "x", agreedPriceUsd = 1 }))
            .AssertProblemAsync(HttpStatusCode.Conflict, EngagementErrorCodes.EngagementClosed);
        var afterClose = (await agency.Owner.GetFromJsonAsync<EngagementOverview>("/api/fix/engagement", JsonDefaults.Options))!.Current!;
        Assert.Equal((EngagementStatus.Closed, 2), (afterClose.Status, afterClose.ClosingReport!.Totals.ListingsChecked));

        // A new cleanup can start once the last one is closed; cancelling keeps no report.
        _factory.Time.Advance(TimeSpan.FromSeconds(1));
        var second = await ReadAsync(await admin.PostAsJsonAsync($"{Base(agency.Id)}/engagements", new { scope = "Re-run", agreedPriceUsd = 0 }));
        var cancelled = await ReadAsync(await admin.PostAsJsonAsync($"{Base(agency.Id)}/engagements/{second.Current!.Id}/close", new { cancel = true }));
        Assert.Equal((EngagementStatus.Cancelled, (object?)null), (cancelled.Past[0].Status, (object?)cancelled.Past[0].ClosingReport));

        await using var scope = _factory.Services.CreateAsyncScope();
        await using var db = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create();
        var actions = await db.AuditLog.Where(a => a.AgencyId == agency.Id && a.EntityType == "fix_engagement")
            .Select(a => new { a.Action, a.ByPlatformAdmin }).ToListAsync();
        Assert.All(actions, a => Assert.True(a.ByPlatformAdmin));
        Assert.Equal(["fix.engagement_agreed", "fix.engagement_agreed", "fix.engagement_cancelled", "fix.engagement_closed", "fix.engagement_updated"],
            actions.Select(a => a.Action).Order());
    }

    [Fact]
    public async Task OnlyPlatformAdmins_ReachTheQuote_AndOnlyForAnAgencyWithFix()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var noFix = await _factory.CreateAgencyAsync(Product.Studio);
        var admin = await _factory.AdminClientAsync();

        await (await agency.Owner.GetAsync(Base(agency.Id))).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await agency.Owner.PostAsJsonAsync($"{Base(agency.Id)}/engagements", new { scope = "x", agreedPriceUsd = 1 }))
            .AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await admin.GetAsync(Base(Guid.NewGuid()))).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await admin.GetAsync(Base(noFix.Id))).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }

    [Fact]
    public async Task AnotherAgency_NeverSeesTheEngagement_AndItsIdIsNotFoundUnderAnotherAgency()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var other = await _factory.CreateAgencyAsync(Product.Fix);
        var admin = await _factory.AdminClientAsync();
        var created = await ReadAsync(await admin.PostAsJsonAsync($"{Base(agency.Id)}/engagements", new { scope = "Full cleanup", agreedPriceUsd = 500 }));
        var id = created.Current!.Id;

        Assert.Null((await other.Owner.GetFromJsonAsync<EngagementOverview>("/api/fix/engagement", JsonDefaults.Options))!.Current);
        await (await admin.PutAsJsonAsync($"{Base(other.Id)}/engagements/{id}", new { scope = "x", agreedPriceUsd = 1 }))
            .AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await admin.PostAsJsonAsync($"{Base(other.Id)}/engagements/{id}/close", new { }))
            .AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        Assert.Empty((await ReadAsync(await admin.GetAsync(Base(other.Id)))).Past);
    }
}
