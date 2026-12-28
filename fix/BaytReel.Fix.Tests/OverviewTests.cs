using System.Net;
using System.Net.Http.Json;
using BaytReel.Core.Checks;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Products;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Tests.Infrastructure;
using BaytReel.Fix.Exports;
using BaytReel.Fix.Overview;
using BaytReel.Fix.Proposals;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Fix.Tests;

[Collection(FixCollection.Name)]
public sealed class OverviewTests(ApiFixture fixture)
{
    private readonly BaytReelApiFactory _factory = fixture.Factory;

    /// <summary>Adds <paramref name="count"/> likely findings of one check, with suggestions, to a listing.</summary>
    private async Task<List<Guid>> LikelyAsync(Guid agencyId, Guid listing, int count, string code = "title_format", FindingSource source = FindingSource.Rule, bool suggestion = true)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agencyId);
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        var findings = Enumerable.Range(0, count).Select(i => new Finding
        {
            Id = Guid.NewGuid(), ListingId = listing, CheckCode = code, Kind = FindingKind.Likely, Severity = FindingSeverity.Polish,
            Source = source, Field = "title", CurrentValue = $"old {i}", SuggestedValue = suggestion ? $"new {i}" : null, Fingerprint = $"l{i}{Guid.NewGuid():N}",
            CreatedAt = DateTimeOffset.UtcNow,
        }).ToList();
        db.Findings.AddRange(findings);
        await db.SaveChangesAsync();
        return findings.Select(f => f.Id).ToList();
    }

    [Fact]
    public async Task Overview_CountsTheCatalogue_GroupsByIssue_WithAnExample_AndTracksProgress()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var (listing, title, outdated) = await _factory.SeedFixAsync(agency.Id, "OV1001");
        await _factory.SeedFixAsync(agency.Id, "OV1002");

        var overview = await agency.Owner.GetFromJsonAsync<FixOverview>("/api/fix/overview", JsonDefaults.Options);

        Assert.Equal(new OverviewTotals(2, 0, 2, 4), overview!.Totals);
        Assert.Equal(new OverviewProgress(0, 4, 0, 0, 0, 0), overview.Progress);
        Assert.Equal([(FindingKind.Confirmed, 2), (FindingKind.Likely, 0), (FindingKind.Verify, 2)], overview.Kinds.Select(k => (k.Kind, k.Count)));
        var titles = Assert.Single(overview.Groups, g => g.CheckCode == "title_format");
        Assert.Equal((FindingKind.Confirmed, 2, 2), (titles.Kind, titles.Count, titles.Listings));
        Assert.Equal(("APARTMENT/SALE/ACHRAFIEH", "Apartment for sale in Achrafieh"), (titles.Example.CurrentValue, titles.Example.SuggestedValue));
        Assert.StartsWith("OV100", titles.Example.ListingRef);
        Assert.Equal((BulkMode.Allowed, true, 2), (titles.Bulk.Mode, titles.Bulk.Unlocked, titles.Bulk.Count));
        var check = Assert.Single(overview.Groups, g => g.CheckCode == "possibly_outdated");
        Assert.Equal((BulkMode.Never, false), (check.Bulk.Mode, check.Bulk.Unlocked));

        (await agency.Owner.PostAsJsonAsync($"/api/fix/findings/{title}/decision", new { action = "approve" })).EnsureSuccessStatusCode();
        (await agency.Owner.PostAsJsonAsync($"/api/fix/findings/{outdated}/decision", new { action = "reject" })).EnsureSuccessStatusCode();
        overview = await agency.Owner.GetFromJsonAsync<FixOverview>("/api/fix/overview", JsonDefaults.Options);
        Assert.Equal(new OverviewProgress(2, 4, 1, 0, 1, 0), overview!.Progress);
        Assert.Equal(new OverviewTotals(2, 1, 1, 2), overview.Totals);
        Assert.NotEqual(Guid.Empty, listing);
    }

    [Fact]
    public async Task LikelyFixes_UnlockBulkApprove_OnlyAfterASampleApprovedOneByOne()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var (listing, _, _) = await _factory.SeedFixAsync(agency.Id, "OV2001");
        var likely = await LikelyAsync(agency.Id, listing, BulkPolicy.SampleSize + 5, "title_format");

        await (await agency.Owner.PostAsJsonAsync("/api/fix/bulk-approve", new { code = "title_format", kind = "likely", expectedCount = likely.Count }))
            .AssertProblemAsync(HttpStatusCode.Conflict, FixErrorCodes.BulkNotAllowed);

        // A sample with one rejection in twenty: 19 of 20 approved is 95%, enough.
        foreach (var (id, i) in likely.Take(BulkPolicy.SampleSize).Select((id, i) => (id, i)))
        {
            (await agency.Owner.PostAsJsonAsync($"/api/fix/findings/{id}/decision", new { action = i == 0 ? "reject" : "approve" })).EnsureSuccessStatusCode();
        }

        var group = Assert.Single((await agency.Owner.GetFromJsonAsync<FixOverview>("/api/fix/overview", JsonDefaults.Options))!.Groups, g => g.CheckCode == "title_format" && g.Kind == FindingKind.Likely);
        Assert.Equal(new GroupBulk(BulkMode.AfterSample, true, 5, BulkPolicy.SampleSize, BulkPolicy.SampleSize - 1, BulkPolicy.SampleSize), group.Bulk);

        var bulk = await (await agency.Owner.PostAsJsonAsync("/api/fix/bulk-approve", new { code = "title_format", kind = "likely", expectedCount = 5 }))
            .Content.ReadFromJsonAsync<BulkApproveResponse>(JsonDefaults.Options);
        Assert.Equal(5, bulk!.Approved);

        // Verify findings are never approved in bulk.
        await (await agency.Owner.PostAsJsonAsync("/api/fix/bulk-approve", new { code = "possibly_outdated", kind = "verify", expectedCount = 1 }))
            .AssertProblemAsync(HttpStatusCode.Conflict, FixErrorCodes.BulkNotAllowed);
    }

    [Theory]
    [InlineData("ai_mismatch", FindingSource.Ai)]
    [InlineData("ai_missing_detail", FindingSource.Ai)]
    [InlineData("ai_typo", FindingSource.Ai)]
    [InlineData("detail_in_text", FindingSource.Rule)]
    [InlineData("shared_cover_photo", FindingSource.Rule)]
    public async Task RiskyChecks_NeverUnlockBulkEvenAfterAnApprovedSample(string code, FindingSource source)
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var (listing, _, _) = await _factory.SeedFixAsync(agency.Id, "OV4001");
        var ids = await LikelyAsync(agency.Id, listing, BulkPolicy.SampleSize + 1, code, source);
        foreach (var id in ids.Take(BulkPolicy.SampleSize))
        {
            (await agency.Owner.PostAsJsonAsync($"/api/fix/findings/{id}/decision", new { action = "approve" })).EnsureSuccessStatusCode();
        }

        var group = Assert.Single((await agency.Owner.GetFromJsonAsync<FixOverview>("/api/fix/overview", JsonDefaults.Options))!.Groups,
            g => g.CheckCode == code);
        Assert.Equal(new GroupBulk(BulkMode.Never, false, 0, 0, 0, 0), group.Bulk);
        await (await agency.Owner.PostAsJsonAsync("/api/fix/bulk-approve", new { code, kind = "likely", expectedCount = 1 }))
            .AssertProblemAsync(HttpStatusCode.Conflict, FixErrorCodes.BulkNotAllowed);
    }

    [Fact]
    public async Task BulkSampleAndCount_IncludeOnlyDeterministicSuggestions()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var (listing, _, _) = await _factory.SeedFixAsync(agency.Id, "OV4002");
        var rules = await LikelyAsync(agency.Id, listing, BulkPolicy.SampleSize + 1);
        var ai = await LikelyAsync(agency.Id, listing, 2, source: FindingSource.Ai);
        await LikelyAsync(agency.Id, listing, 1, suggestion: false);
        foreach (var id in rules.Take(BulkPolicy.SampleSize - 1).Append(ai[0]))
        {
            (await agency.Owner.PostAsJsonAsync($"/api/fix/findings/{id}/decision", new { action = "approve" })).EnsureSuccessStatusCode();
        }

        async Task<GroupBulk> Bulk() => Assert.Single(
            (await agency.Owner.GetFromJsonAsync<FixOverview>("/api/fix/overview", JsonDefaults.Options))!.Groups,
            g => g.CheckCode == "title_format" && g.Kind == FindingKind.Likely).Bulk;
        var before = await Bulk();
        Assert.False(before.Unlocked);
        Assert.Equal(BulkPolicy.SampleSize - 1, before.SampleDecided);
        Assert.Equal(2, before.Count);
        (await agency.Owner.PostAsJsonAsync($"/api/fix/findings/{rules[BulkPolicy.SampleSize - 1]}/decision", new { action = "approve" })).EnsureSuccessStatusCode();

        var after = await Bulk();
        Assert.True(after.Unlocked);
        Assert.Equal(1, after.Count);
        var bulk = await (await agency.Owner.PostAsJsonAsync("/api/fix/bulk-approve", new { code = "title_format", kind = "likely", expectedCount = 1 }))
            .Content.ReadFromJsonAsync<BulkApproveResponse>(JsonDefaults.Options);
        Assert.Equal(1, bulk!.Approved);
        var remaining = Assert.Single((await agency.Owner.GetFromJsonAsync<FixOverview>("/api/fix/overview", JsonDefaults.Options))!.Groups,
            g => g.CheckCode == "title_format" && g.Kind == FindingKind.Likely);
        Assert.Equal(2, remaining.Count); // the AI and no-value finding remain open
        Assert.Equal(0, remaining.Bulk.Count);
    }

    [Fact]
    public async Task ASampleWithTooManyEdits_KeepsBulkLocked()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var (listing, _, _) = await _factory.SeedFixAsync(agency.Id, "OV3001");
        var likely = await LikelyAsync(agency.Id, listing, BulkPolicy.SampleSize + 2);
        foreach (var (id, i) in likely.Take(BulkPolicy.SampleSize).Select((id, i) => (id, i)))
        {
            object decision = i < 3 ? new { action = "edit", value = "better" } : new { action = "approve" };
            (await agency.Owner.PostAsJsonAsync($"/api/fix/findings/{id}/decision", decision)).EnsureSuccessStatusCode();
        }

        var group = Assert.Single((await agency.Owner.GetFromJsonAsync<FixOverview>("/api/fix/overview", JsonDefaults.Options))!.Groups,
            g => g.CheckCode == "title_format" && g.Kind == FindingKind.Likely);
        Assert.False(group.Bulk.Unlocked);
        await (await agency.Owner.PostAsJsonAsync("/api/fix/bulk-approve", new { code = "title_format", kind = "likely", expectedCount = 2 }))
            .AssertProblemAsync(HttpStatusCode.Conflict, FixErrorCodes.BulkNotAllowed);
    }

    [Fact]
    public async Task RecentDecisions_ShowWhoDecided_AndABulkApprovalAsOneLine()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var agent = await _factory.AddMemberAsync(agency, "Agent");
        var (_, title, outdated) = await _factory.SeedFixAsync(agency.Id, "OV4001");
        await _factory.SeedFixAsync(agency.Id, "OV4002");
        await _factory.SeedFixAsync(agency.Id, "OV4003");
        (await agent.PostAsJsonAsync($"/api/fix/findings/{outdated}/decision", new { action = "reject", reason = "Still available" })).EnsureSuccessStatusCode();
        _factory.Time.Advance(TimeSpan.FromSeconds(1));
        (await agent.PostAsJsonAsync($"/api/fix/findings/{title}/decision", new { action = "approve" })).EnsureSuccessStatusCode();
        _factory.Time.Advance(TimeSpan.FromSeconds(1));
        var bulk = await (await agency.Owner.PostAsJsonAsync("/api/fix/bulk-approve", new { code = "title_format", expectedCount = 2 }))
            .Content.ReadFromJsonAsync<BulkApproveResponse>(JsonDefaults.Options);

        var recent = await agency.Owner.GetFromJsonAsync<List<RecentDecision>>("/api/fix/decisions", JsonDefaults.Options);

        Assert.Equal(3, recent!.Count);
        Assert.Equal((bulk!.BatchId, 2, "title_format"), (recent[0].BatchId!.Value, recent[0].Count, recent[0].CheckCode));
        Assert.Equal((title, ProposalStatus.Approved, "OV4001", "Agent"), (recent[1].FindingId!.Value, recent[1].Status, recent[1].ListingRef, recent[1].DecidedByName));
        Assert.Equal((outdated, ProposalStatus.Rejected), (recent[2].FindingId!.Value, recent[2].Status));
        await (await agency.Owner.GetAsync("/api/fix/decisions?limit=500")).AssertValidationErrorAsync("limit", ValidationCodes.OutOfRange);
    }

    [Fact]
    public async Task AnotherAgency_SeesOnlyItsOwn_AndWithoutFixItIsNotFound()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var (_, title, _) = await _factory.SeedFixAsync(agency.Id, "OV5001");
        (await agency.Owner.PostAsJsonAsync($"/api/fix/findings/{title}/decision", new { action = "approve" })).EnsureSuccessStatusCode();

        var other = await _factory.CreateAgencyAsync(Product.Fix);
        var theirs = await other.Owner.GetFromJsonAsync<FixOverview>("/api/fix/overview", JsonDefaults.Options);
        Assert.Equal((0, 0), (theirs!.Totals.ListingsChecked, theirs.Groups.Count));
        Assert.Empty((await other.Owner.GetFromJsonAsync<List<RecentDecision>>("/api/fix/decisions", JsonDefaults.Options))!);

        var withoutFix = await _factory.CreateAgencyAsync();
        await (await withoutFix.Owner.GetAsync("/api/fix/overview")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await withoutFix.Owner.GetAsync("/api/fix/decisions")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }

    [Fact]
    public void Export_SaysToReplaceOrRemoveAPieceOfAField()
    {
        var csv = System.Text.Encoding.UTF8.GetString(ExportCsv.Write(
        [
            new ExportRow("CD1", null, "description", "175 sqm", "175 m²", "size_format", ProposalStatus.Approved, null, null, DateTimeOffset.UnixEpoch, Part: true),
            new ExportRow("CD1", null, "description", "Call us on 81000760", "", "ai_typo", ProposalStatus.Approved, null, null, DateTimeOffset.UnixEpoch, Part: true),
        ], "en"));
        Assert.Contains("Approved: replace this text in the field", csv);
        Assert.Contains("Approved: remove this text from the field", csv);
    }
}
