using System.Net.Http.Json;
using BaytReel.Core.Checks;
using BaytReel.Core.Common;
using BaytReel.Core.Jobs;
using BaytReel.Core.Products;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Tests.Infrastructure;
using BaytReel.Fix.Exports;
using BaytReel.Fix.Report;
using BaytReel.Fix.Verification;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Fix.Tests;

[Collection(FixCollection.Name)]
public sealed class ReportTests(ApiFixture fixture)
{
    private readonly BaytReelApiFactory _factory = fixture.Factory;

    [Fact]
    public async Task Report_CountsEachCheck_FromFindingToExport_WithARealExample()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var (_, title1, outdated1) = await _factory.SeedFixAsync(agency.Id, "RP1001");
        var (_, title2, _) = await _factory.SeedFixAsync(agency.Id, "RP1002");
        await _factory.SeedFixAsync(agency.Id, "RP1003");
        (await agency.Owner.PostAsJsonAsync($"/api/fix/findings/{title1}/decision", new { action = "approve" })).EnsureSuccessStatusCode();
        (await agency.Owner.PostAsJsonAsync($"/api/fix/findings/{title2}/decision", new { action = "reject" })).EnsureSuccessStatusCode();
        (await agency.Owner.PostAsJsonAsync($"/api/fix/findings/{outdated1}/decision", new { action = "approve" })).EnsureSuccessStatusCode();
        var export = (await (await agency.Owner.PostAsJsonAsync("/api/fix/exports", new { language = "en" }))
            .Content.ReadFromJsonAsync<ExportResponse>(JsonDefaults.Options))!;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agency.Id);
            await scope.ServiceProvider.GetRequiredService<BuildExportHandler>()
                .HandleAsync(new BuildFixExport(export.Id), new JobContext(Guid.NewGuid(), BuildExportHandler.JobType, agency.Id, 1, 3), default);
            await scope.ServiceProvider.GetRequiredService<VerifyFixesHandler>()
                .HandleAsync(new VerifyFixes(Guid.NewGuid()), new JobContext(Guid.NewGuid(), VerifyFixesHandler.JobType, agency.Id, 1, 3), default);
        }

        var report = await agency.Owner.GetFromJsonAsync<FixReport>("/api/fix/report", JsonDefaults.Options);

        Assert.Equal(new ReportTotals(3, 3, 6, 3, 2, 1, 0, 2, 0), report!.Totals);
        var titles = Assert.Single(report.Checks, c => c.CheckCode == "title_format");
        Assert.Equal(new ReportCheck("title_format", FindingKind.Confirmed, 3, 1, 1, 1, 1, 0), titles);
        var example = Assert.Single(report.Examples);
        Assert.Equal(("RP1001", "title", "APARTMENT/SALE/ACHRAFIEH", "Apartment for sale in Achrafieh", false),
            (example.ListingRef, example.Field, example.Before, example.After, example.Live));
        Assert.NotNull(report.FirstDecisionAt);
        Assert.NotNull(report.LastExportAt);

        var other = await _factory.CreateAgencyAsync(Product.Fix);
        var theirs = await other.Owner.GetFromJsonAsync<FixReport>("/api/fix/report", JsonDefaults.Options);
        Assert.Equal(0, theirs!.Totals.Found);
        Assert.Empty(theirs.Examples);
    }
}
