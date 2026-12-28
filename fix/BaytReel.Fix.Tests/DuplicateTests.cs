using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BaytReel.Core.Checks;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Listings;
using BaytReel.Core.Products;
using BaytReel.Core.Sources;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Tests.Infrastructure;
using BaytReel.Fix.Data;
using BaytReel.Fix.Duplicates;
using BaytReel.Fix.Exports;
using BaytReel.Fix.Proposals;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Fix.Tests;

[Collection(FixCollection.Name)]
public sealed class DuplicateTests(ApiFixture fixture)
{
    private readonly BaytReelApiFactory _factory = fixture.Factory;

    /// <summary>Two listings of the same flat under different REFs, a third that differs, then the checks.</summary>
    private async Task<(Guid First, Guid Second, Guid Other)> SeedAsync(Guid agencyId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agencyId);
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        var store = scope.ServiceProvider.GetRequiredService<ListingStore>();
        var source = new ListingSource { Id = Guid.NewGuid(), Kind = ListingSourceKind.Website, Name = "Website", CreatedAt = DateTimeOffset.UtcNow };
        db.ListingSources.Add(source);
        await db.SaveChangesAsync();

        async Task<Guid> Add(string reference, long price, long size, long bedrooms)
        {
            var content = new ListingContent
            {
                Ref = reference,
                DealType = "sale",
                Category = "Apartment",
                Title = $"{bedrooms}-bedroom apartment for sale in Achrafieh",
                PriceAmount = price,
                PriceCurrency = "usd",
                PricePeriod = PricePeriod.Total,
                Location = "Achrafieh",
                Attributes = new()
                {
                    ["property_type"] = JsonSerializer.SerializeToElement("apartment"),
                    ["size_sqm"] = JsonSerializer.SerializeToElement(size),
                    ["bedrooms"] = JsonSerializer.SerializeToElement(bedrooms),
                },
                PhotoUrls = [$"https://agency.example/p/{reference}/1.jpg"],
            };
            _factory.Time.Advance(TimeSpan.FromSeconds(1));
            return (await store.UpsertFromSourceAsync(source, new SourceItem(reference, $"https://agency.example/p/{reference}", null, content), default)).ListingId;
        }

        var first = await Add("DP1001", 250_000, 180, 3);
        var second = await Add("DP1002", 240_000, 178, 3);
        var other = await Add("DP1003", 250_000, 180, 4);
        await CheckAsync(agencyId);
        return (first, second, other);
    }

    private async Task CheckAsync(Guid agencyId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agencyId);
        await scope.ServiceProvider.GetRequiredService<CheckRunner>().RunAsync(default);
    }

    private async Task<List<Finding>> FindingsAsync(Guid agencyId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        await using var db = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create();
        return await db.Findings.AsNoTracking().Where(f => f.AgencyId == agencyId && f.CheckCode == NearDuplicateRule.RuleCode).ToListAsync();
    }

    [Fact]
    public async Task KeepingOne_ProposesRemovingTheOthers_IsNotRaisedAgain_AndCanBeUndone()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var agent = await _factory.AddMemberAsync(agency);
        var viewer = await _factory.AddMemberAsync(agency);
        var (first, second, other) = await SeedAsync(agency.Id);

        var groups = await viewer.GetFromJsonAsync<List<DuplicateGroupResponse>>("/api/fix/duplicates", JsonDefaults.Options);
        var group = Assert.Single(groups!);
        Assert.Equal([first, second], group.Listings.Select(l => l.Id));
        Assert.DoesNotContain(group.Listings, l => l.Id == other);
        Assert.Equal(DuplicateEndpoints.Open, group.Status);
        Assert.Equal(["facts"], group.Reasons);
        Assert.Equal("https://agency.example/p/DP1001", group.Listings[0].Link);

        await (await agent.PostAsJsonAsync($"/api/fix/duplicates/{group.Key}/decision", new { action = "keep", keep = other }))
            .AssertValidationErrorAsync("keep", ValidationCodes.Unsupported);
        await (await agent.PostAsJsonAsync($"/api/fix/duplicates/{group.Key}/decision", new { action = "merge" }))
            .AssertValidationErrorAsync("action", ValidationCodes.Unsupported);

        var decided = await (await agent.PostAsJsonAsync($"/api/fix/duplicates/{group.Key}/decision", new { action = "keep", keep = first }))
            .Content.ReadFromJsonAsync<DuplicateGroupResponse>(JsonDefaults.Options);
        Assert.Equal((DuplicateEndpoints.Kept, first), (decided!.Status, decided.KeptListingId));
        Assert.Empty((await agent.GetFromJsonAsync<List<DuplicateGroupResponse>>("/api/fix/duplicates", JsonDefaults.Options))!);

        var removal = Assert.Single((await agent.GetFromJsonAsync<List<ProposalResponse>>($"/api/fix/listings/{second}/proposals", JsonDefaults.Options))!);
        Assert.Equal((ProposalStatus.Approved, "status", "removed", "DP1001"), (removal.Status, removal.Field, removal.NewValue, removal.Reason));
        var kept = Assert.Single((await agent.GetFromJsonAsync<List<ProposalResponse>>($"/api/fix/listings/{first}/proposals", JsonDefaults.Options))!);
        Assert.Equal(ProposalStatus.Rejected, kept.Status);

        // The listings are unchanged and the next check run raises nothing new for the decided group.
        await CheckAsync(agency.Id);
        var findings = await FindingsAsync(agency.Id);
        Assert.Equal(2, findings.Count);
        Assert.DoesNotContain(findings, f => f.Status == FindingStatus.Open);

        Assert.Equal(HttpStatusCode.NoContent, (await agent.DeleteAsync($"/api/fix/duplicates/{group.Key}/decision")).StatusCode);
        Assert.Equal(DuplicateEndpoints.Open, Assert.Single((await agent.GetFromJsonAsync<List<DuplicateGroupResponse>>("/api/fix/duplicates", JsonDefaults.Options))!).Status);
        Assert.Empty((await agent.GetFromJsonAsync<List<ProposalResponse>>($"/api/fix/listings/{second}/proposals", JsonDefaults.Options))!);
    }

    [Fact]
    public async Task NotDuplicates_RejectsTheGroup_TheExportNamesTheKeptListing_AndAnotherAgencyGets404()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var (first, _, _) = await SeedAsync(agency.Id);
        var key = Assert.Single((await agency.Owner.GetFromJsonAsync<List<DuplicateGroupResponse>>("/api/fix/duplicates", JsonDefaults.Options))!).Key;

        var other = await _factory.CreateAgencyAsync(Product.Fix);
        await (await other.Owner.GetAsync($"/api/fix/duplicates/{key}")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await other.Owner.PostAsJsonAsync($"/api/fix/duplicates/{key}/decision", new { action = "not_duplicates" }))
            .AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);

        var rejected = await (await agency.Owner.PostAsJsonAsync($"/api/fix/duplicates/{key}/decision", new { action = "not_duplicates" }))
            .Content.ReadFromJsonAsync<DuplicateGroupResponse>(JsonDefaults.Options);
        Assert.Equal((DuplicateEndpoints.NotDuplicates, (Guid?)null), (rejected!.Status, rejected.KeptListingId));
        await CheckAsync(agency.Id);
        Assert.All(await FindingsAsync(agency.Id), f => Assert.Equal(FindingStatus.Rejected, f.Status));

        // Changing one's mind: keep the first after all; the removal goes out in the export, then is locked.
        (await agency.Owner.PostAsJsonAsync($"/api/fix/duplicates/{key}/decision", new { action = "keep", keep = first })).EnsureSuccessStatusCode();
        var export = (await (await agency.Owner.PostAsJsonAsync("/api/fix/exports", new { language = "en" })).Content.ReadFromJsonAsync<ExportResponse>(JsonDefaults.Options))!;
        Assert.Equal(1, export.Rows);
        await (await agency.Owner.DeleteAsync($"/api/fix/duplicates/{key}/decision")).AssertProblemAsync(HttpStatusCode.Conflict, FixErrorCodes.AlreadyExported);
        var locked = await agency.Owner.GetFromJsonAsync<DuplicateGroupResponse>($"/api/fix/duplicates/{key}", JsonDefaults.Options);
        Assert.Equal((DuplicateEndpoints.Kept, true), (locked!.Status, locked.Exported));
        var csv = System.Text.Encoding.UTF8.GetString(ExportCsv.Write(
            [new ExportRow("DP1002", null, "status", null, "removed", NearDuplicateRule.RuleCode, ProposalStatus.Approved, "DP1001", null, DateTimeOffset.UnixEpoch)], "en"));
        Assert.Contains(",status,,removed,near duplicate,Approved,Duplicate of DP1001; take this one down,", csv);
    }
    [Fact]
    public async Task PartialExportedGroup_CanCompleteTheOriginalDecision_WithoutChangingExport()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var (first, second, _) = await SeedAsync(agency.Id);
        var group = Assert.Single((await agency.Owner.GetFromJsonAsync<List<DuplicateGroupResponse>>("/api/fix/duplicates", JsonDefaults.Options))!);
        var keepFinding = group.Listings.Single(l => l.Id == first).FindingId;
        var removeFinding = group.Listings.Single(l => l.Id == second).FindingId;
        var url = $"/api/fix/duplicates/{group.Key}/decision";

        // New individual decisions are rejected. History undo now applies to the whole group.
        await (await agency.Owner.PostAsJsonAsync($"/api/fix/findings/{keepFinding}/decision", new { action = "approve" }))
            .AssertValidationErrorAsync("action", ValidationCodes.NotAllowed);
        (await agency.Owner.PostAsJsonAsync(url, new { action = "keep", keep = first })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NoContent, (await agency.Owner.DeleteAsync($"/api/fix/findings/{keepFinding}/decision")).StatusCode);
        Assert.All(await FindingsAsync(agency.Id), f => Assert.Equal(FindingStatus.Open, f.Status));
        (await agency.Owner.PostAsJsonAsync(url, new { action = "keep", keep = first })).EnsureSuccessStatusCode();
        (await agency.Owner.PostAsJsonAsync("/api/fix/exports", new { language = "en" })).EnsureSuccessStatusCode();
        await (await agency.Owner.DeleteAsync($"/api/fix/findings/{keepFinding}/decision"))
            .AssertProblemAsync(HttpStatusCode.Conflict, FixErrorCodes.AlreadyExported);

        // Reproduce data left by the old history Undo endpoint: the kept member reopened,
        // but the removal on the other member is already in an export.
        Guid exportedProposal;
        Guid? exportId;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agency.Id);
            var core = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
            var fix = scope.ServiceProvider.GetRequiredService<FixDbContext>();
            var removal = await fix.Proposals.SingleAsync(p => p.FindingId == removeFinding);
            (exportedProposal, exportId) = (removal.Id, removal.ExportId);
            Assert.NotNull(exportId);
            fix.Proposals.Remove(await fix.Proposals.SingleAsync(p => p.FindingId == keepFinding));
            var finding = await core.Findings.SingleAsync(f => f.Id == keepFinding);
            finding.Status = FindingStatus.Open;
            finding.ClosedAt = null;
            await fix.SaveChangesAsync();
            await core.SaveChangesAsync();
        }

        var pending = Assert.Single((await agency.Owner.GetFromJsonAsync<List<DuplicateGroupResponse>>("/api/fix/duplicates", JsonDefaults.Options))!);
        Assert.Equal(DuplicateEndpoints.Open, pending.Status);
        Assert.True(pending.Exported);
        Assert.Equal([first], pending.AllowedKeepIds!);
        Assert.Equal(2, pending.Listings.Count);
        var detail = await agency.Owner.GetFromJsonAsync<DuplicateGroupResponse>($"/api/fix/duplicates/{group.Key}", JsonDefaults.Options);
        Assert.Equal(DuplicateEndpoints.Open, detail!.Status);
        await (await agency.Owner.PostAsJsonAsync(url, new { action = "not_duplicates" }))
            .AssertProblemAsync(HttpStatusCode.Conflict, FixErrorCodes.AlreadyExported);
        await (await agency.Owner.PostAsJsonAsync(url, new { action = "keep", keep = second }))
            .AssertProblemAsync(HttpStatusCode.Conflict, FixErrorCodes.AlreadyExported);
        var repaired = await (await agency.Owner.PostAsJsonAsync(url, new { action = "keep", keep = first }))
            .Content.ReadFromJsonAsync<DuplicateGroupResponse>(JsonDefaults.Options);
        Assert.Equal((DuplicateEndpoints.Kept, first, true), (repaired!.Status, repaired.KeptListingId, repaired.Exported));
        Assert.Equal((1, 0), (repaired.ReviewedCount, repaired.ApprovedCount));

        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agency.Id);
            var fix = scope.ServiceProvider.GetRequiredService<FixDbContext>();
            var removal = await fix.Proposals.SingleAsync(p => p.FindingId == removeFinding);
            Assert.Equal((exportedProposal, exportId, "removed"), (removal.Id, removal.ExportId, removal.NewValue));
        }

        await CheckAsync(agency.Id);
        Assert.DoesNotContain(await FindingsAsync(agency.Id), f => f.Status == FindingStatus.Open);
        Assert.Empty((await agency.Owner.GetFromJsonAsync<List<DuplicateGroupResponse>>("/api/fix/duplicates", JsonDefaults.Options))!);
    }

    [Fact]
    public async Task LegacyIndividualExport_DoesNotPretendTheGroupWasDecided()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var (first, second, _) = await SeedAsync(agency.Id);
        var group = Assert.Single((await agency.Owner.GetFromJsonAsync<List<DuplicateGroupResponse>>("/api/fix/duplicates", JsonDefaults.Options))!);
        var findingId = group.Listings.Single(l => l.Id == first).FindingId;
        var legacyId = Guid.NewGuid();
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agency.Id);
            var core = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
            var fix = scope.ServiceProvider.GetRequiredService<FixDbContext>();
            var userId = await core.Memberships.Select(m => m.UserId).SingleAsync();
            var finding = await core.Findings.SingleAsync(f => f.Id == findingId);
            finding.Status = FindingStatus.Accepted;
            finding.ClosedAt = _factory.Time.GetUtcNow();
            fix.Proposals.Add(new Proposal
            {
                Id = legacyId, ListingId = first, FindingId = findingId,
                Status = ProposalStatus.Approved, DecidedByUserId = userId, DecidedAt = _factory.Time.GetUtcNow(),
            });
            await fix.SaveChangesAsync();
            await core.SaveChangesAsync();
        }
        (await agency.Owner.PostAsJsonAsync("/api/fix/exports", new { language = "en" })).EnsureSuccessStatusCode();
        var pending = Assert.Single((await agency.Owner.GetFromJsonAsync<List<DuplicateGroupResponse>>("/api/fix/duplicates", JsonDefaults.Options))!);
        Assert.Equal(DuplicateEndpoints.Open, pending.Status);
        Assert.False(pending.Exported);
        Assert.Equal(2, pending.Listings.Count);
        var url = $"/api/fix/duplicates/{group.Key}/decision";
        var decision = await (await agency.Owner.PostAsJsonAsync(url, new { action = "keep", keep = second }))
            .Content.ReadFromJsonAsync<DuplicateGroupResponse>(JsonDefaults.Options);
        Assert.Equal((DuplicateEndpoints.Kept, second, false), (decision!.Status, decision.KeptListingId, decision.Exported));
        Assert.Equal(2, decision.Listings.Count);
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agency.Id);
            var fix = scope.ServiceProvider.GetRequiredService<FixDbContext>();
            var legacy = await fix.Proposals.SingleAsync(p => p.Id == legacyId);
            Assert.NotNull(legacy.ExportId);
            Assert.Null(legacy.NewValue);
            var removal = await fix.Proposals.SingleAsync(p => p.ListingId == first && p.Id != legacyId);
            Assert.Null(removal.ExportId);
            Assert.Equal("removed", removal.NewValue);
        }

        await CheckAsync(agency.Id);
        Assert.DoesNotContain(await FindingsAsync(agency.Id), f => f.Status == FindingStatus.Open);
        Assert.Equal(HttpStatusCode.NoContent, (await agency.Owner.DeleteAsync(url)).StatusCode);
        var reopened = Assert.Single((await agency.Owner.GetFromJsonAsync<List<DuplicateGroupResponse>>("/api/fix/duplicates", JsonDefaults.Options))!);
        Assert.Equal(DuplicateEndpoints.Open, reopened.Status);
        Assert.Equal(2, reopened.Listings.Count);
    }

}
