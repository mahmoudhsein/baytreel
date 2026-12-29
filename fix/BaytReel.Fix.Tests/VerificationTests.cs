using System.Net.Http.Json;
using System.Text.Json;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Jobs;
using BaytReel.Core.Listings;
using BaytReel.Core.Products;
using BaytReel.Core.Sources;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Tests.Infrastructure;
using BaytReel.Fix.Exports;
using BaytReel.Fix.Overview;
using BaytReel.Fix.Proposals;
using BaytReel.Fix.Verification;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Fix.Tests;

[Collection(FixCollection.Name)]
public sealed class VerificationTests(ApiFixture fixture)
{
    private readonly BaytReelApiFactory _factory = fixture.Factory;

    private async Task<Guid> ExportAsync(TestAgency agency, bool build = true)
    {
        var export = await (await agency.Owner.PostAsJsonAsync("/api/fix/exports", new { language = "en" }))
            .Content.ReadFromJsonAsync<ExportResponse>(JsonDefaults.Options);
        if (build)
        {
            await BuildAsync(agency.Id, export!.Id);
        }

        return export!.Id;
    }

    private async Task BuildAsync(Guid agencyId, Guid exportId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agencyId);
        var handler = scope.ServiceProvider.GetRequiredService<BuildExportHandler>();
        await handler.HandleAsync(new BuildFixExport(exportId),
            new JobContext(Guid.NewGuid(), BuildExportHandler.JobType, agencyId, 1, 3), default);
    }

    /// <summary>What the agency publishes after applying the export: the seeded listing with another title.</summary>
    private async Task RepublishAsync(Guid agencyId, string reference, string title)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agencyId);
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        var source = await db.ListingSources.SingleAsync(s => s.Name == "Website " + reference);
        var content = new ListingContent
        {
            Ref = reference,
            DealType = "sale",
            Category = "Apartment",
            Title = title,
            PriceAmount = 250_000,
            PriceCurrency = "usd",
            PricePeriod = PricePeriod.Total,
            Location = "Achrafieh",
            Attributes = new() { ["size_sqm"] = JsonSerializer.SerializeToElement(180) },
            PhotoUrls = [$"https://agency.example/p/{reference}/1.jpg"],
        };
        await scope.ServiceProvider.GetRequiredService<ListingStore>()
            .UpsertFromSourceAsync(source, new SourceItem(reference, $"https://agency.example/p/{reference}", null, content), default);
    }

    private async Task VerifyAsync(Guid agencyId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agencyId);
        var handler = scope.ServiceProvider.GetRequiredService<VerifyFixesHandler>();
        var context = new JobContext(Guid.NewGuid(), VerifyFixesHandler.JobType, agencyId, 1, 3);
        await handler.HandleAsync(new VerifyFixes(Guid.NewGuid()), context, default);
    }

    [Fact]
    public async Task ASyncAfterTheExport_MarksFixesLive_OnlyWhenTheSiteShowsThem()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var (_, applied, _) = await _factory.SeedFixAsync(agency.Id, "VF1001");
        var (_, waiting, followUp) = await _factory.SeedFixAsync(agency.Id, "VF1002");
        var (_, notExported, _) = await _factory.SeedFixAsync(agency.Id, "VF1003");
        (await agency.Owner.PostAsJsonAsync($"/api/fix/findings/{applied}/decision", new { action = "approve" })).EnsureSuccessStatusCode();
        (await agency.Owner.PostAsJsonAsync($"/api/fix/findings/{waiting}/decision", new { action = "edit", value = "Sea view apartment in Achrafieh" })).EnsureSuccessStatusCode();
        (await agency.Owner.PostAsJsonAsync($"/api/fix/findings/{followUp}/decision", new { action = "approve" })).EnsureSuccessStatusCode();
        await ExportAsync(agency);
        (await agency.Owner.PostAsJsonAsync($"/api/fix/findings/{notExported}/decision", new { action = "approve" })).EnsureSuccessStatusCode();

        var overview = await agency.Owner.GetFromJsonAsync<FixOverview>("/api/fix/overview", JsonDefaults.Options);
        Assert.Equal(new VerificationSummary(3, 0, 0, 0, 3, null), overview!.Verification);

        // The agency applied one title; the other listing still shows the old one. Extra spaces don't matter.
        await RepublishAsync(agency.Id, "VF1001", "  Apartment for sale   in Achrafieh ");
        await VerifyAsync(agency.Id);
        await VerifyAsync(agency.Id); // a second run is harmless

        var summary = (await agency.Owner.GetFromJsonAsync<FixOverview>("/api/fix/overview", JsonDefaults.Options))!.Verification;
        Assert.Equal((3, 1, 1, 1, 0), (summary.Exported, summary.Live, summary.NotLive, summary.CannotCheck, summary.NotCheckedYet));
        Assert.NotNull(summary.CheckedAt);

        var notLive = await agency.Owner.GetFromJsonAsync<VerificationResponse>("/api/fix/verification", JsonDefaults.Options);
        var item = Assert.Single(notLive!.Items);
        Assert.Equal(("VF1002", "title", "Sea view apartment in Achrafieh", "APARTMENT/SALE/ACHRAFIEH", "https://agency.example/p/VF1002"),
            (item.ListingRef, item.Field, item.NewValue, item.CurrentValue, item.ListingUrl));
        Assert.Equal("title_format", item.CheckCode);

        var live = Assert.Single((await agency.Owner.GetFromJsonAsync<VerificationResponse>("/api/fix/verification?status=live", JsonDefaults.Options))!.Items);
        Assert.Equal(("VF1001", LiveCheck.Live), (live.ListingRef, live.LiveCheck));
        Assert.NotNull(live.AppliedAt);

        // The site goes back to the old title: no longer live.
        await RepublishAsync(agency.Id, "VF1001", "APARTMENT/SALE/ACHRAFIEH");
        await VerifyAsync(agency.Id);
        summary = (await agency.Owner.GetFromJsonAsync<FixOverview>("/api/fix/overview", JsonDefaults.Options))!.Verification;
        Assert.Equal((0, 2), (summary.Live, summary.NotLive));

        await (await agency.Owner.GetAsync("/api/fix/verification?status=maybe")).AssertValidationErrorAsync("status", ValidationCodes.Unsupported);
    }

    [Fact]
    public async Task APendingExport_IsNotVerifiedUntilItsFileIsReady()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var (_, title, _) = await _factory.SeedFixAsync(agency.Id, "VF3001");
        (await agency.Owner.PostAsJsonAsync($"/api/fix/findings/{title}/decision", new { action = "approve" })).EnsureSuccessStatusCode();
        var export = await ExportAsync(agency, build: false);

        await VerifyAsync(agency.Id);
        var before = (await agency.Owner.GetFromJsonAsync<VerificationResponse>("/api/fix/verification", JsonDefaults.Options))!;
        Assert.Equal(0, before.Summary.Exported);
        Assert.Empty(before.Items);

        await BuildAsync(agency.Id, export);
        await VerifyAsync(agency.Id);
        var after = (await agency.Owner.GetFromJsonAsync<VerificationResponse>("/api/fix/verification", JsonDefaults.Options))!;
        Assert.Equal(1, after.Summary.Exported);
        Assert.Single(after.Items);
    }

    [Fact]
    public async Task AnotherAgency_SeesNoneOfTheVerifiedFixes()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var other = await _factory.CreateAgencyAsync(Product.Fix);
        var (_, title, _) = await _factory.SeedFixAsync(agency.Id, "VF2001");
        (await agency.Owner.PostAsJsonAsync($"/api/fix/findings/{title}/decision", new { action = "approve" })).EnsureSuccessStatusCode();
        await ExportAsync(agency);
        await VerifyAsync(agency.Id);
        await VerifyAsync(other.Id);

        var mine = await agency.Owner.GetFromJsonAsync<VerificationResponse>("/api/fix/verification", JsonDefaults.Options);
        Assert.Single(mine!.Items);
        var theirs = await other.Owner.GetFromJsonAsync<VerificationResponse>("/api/fix/verification", JsonDefaults.Options);
        Assert.Empty(theirs!.Items);
        Assert.Equal(0, theirs.Summary.Exported);
    }

    [Fact]
    public async Task AFinishedSync_EnqueuesVerificationOnce()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var run = new SyncRun { Id = Guid.NewGuid(), AgencyId = agency.Id, SourceId = Guid.NewGuid(), StartedAt = DateTimeOffset.UtcNow };
        await using var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agency.Id);
        var listener = Assert.Single(scope.ServiceProvider.GetServices<ISyncFinishedListener>(), l => l is VerifyAfterSync);
        await listener.OnSyncFinishedAsync(run, default);
        await listener.OnSyncFinishedAsync(run, default);

        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        Assert.Equal(1, await db.Jobs.CountAsync(j => j.Type == VerifyFixesHandler.JobType && j.AgencyId == agency.Id));
    }

    [Theory]
    [InlineData("title", "Sea view", "Sea view", false, LiveCheck.Live)]
    [InlineData("title", "Sea view", "SEA VIEW", false, LiveCheck.NotLive)]
    [InlineData("deal_type", "rent", "Rent", false, LiveCheck.Live)]
    [InlineData("price_amount", "250000", "250000", false, LiveCheck.Live)]
    [InlineData("price_amount", "250,000", "250000", false, LiveCheck.Live)]
    [InlineData("photos", "x", "x", false, LiveCheck.CannotCheck)]
    [InlineData("description", "", "Nice flat, sea view.", true, LiveCheck.Live)]
    [InlineData("description", "", "Nice flat, PAINT HOUSE view.", true, LiveCheck.NotLive)]
    public void Verifier_ComparesTheApprovedValue(string field, string? newValue, string current, bool part, LiveCheck expected)
    {
        var listing = new Listing { Vertical = "real_estate", ContentHash = "x" };
        switch (field)
        {
            case "title": listing.Title = current; break;
            case "deal_type": listing.DealType = current; break;
            case "price_amount": listing.PriceAmount = long.Parse(current, System.Globalization.CultureInfo.InvariantCulture); break;
            case "description": listing.Description = current; break;
        }

        var proposal = new Proposal { Field = field, OldValue = part ? "PAINT HOUSE" : "old", NewValue = part ? null : newValue };
        Assert.Equal(expected, FixVerifier.Check(proposal, listing, part));
    }

    [Fact]
    public void Verifier_CountsARemovalOnceTheListingLeftTheSite_AndAFixWithoutValueOnceTheFieldChanged()
    {
        var listing = new Listing { Vertical = "real_estate", ContentHash = "x", Status = ListingStatus.Active };
        var removal = new Proposal { Field = "status", NewValue = "removed" };
        Assert.Equal(LiveCheck.NotLive, FixVerifier.Check(removal, listing, false));
        Assert.Equal(LiveCheck.Live, FixVerifier.Check(removal, listing, false, goneFromSite: true));
        listing.Status = ListingStatus.PossiblyRemoved;
        Assert.Equal(LiveCheck.Live, FixVerifier.Check(removal, listing, false));

        var missingBedrooms = new Proposal { Field = "attributes.bedrooms", OldValue = null, NewValue = null };
        Assert.Equal(LiveCheck.NotLive, FixVerifier.Check(missingBedrooms, listing, false));
        listing.Attributes["bedrooms"] = JsonSerializer.SerializeToElement(3);
        Assert.Equal(LiveCheck.Live, FixVerifier.Check(missingBedrooms, listing, false));

        Assert.Equal(LiveCheck.CannotCheck, FixVerifier.Check(new Proposal { Field = null }, listing, false));
        Assert.Equal(LiveCheck.CannotCheck, FixVerifier.Check(new Proposal { Field = "title", NewValue = "x" }, null, false));
        Assert.Equal(LiveCheck.CannotCheck, FixVerifier.Check(new Proposal { Field = "description", OldValue = "call 81••••60", NewValue = "" }, listing, true));
    }
}
