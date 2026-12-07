using System.IO.Compression;
using System.Net.Http.Json;
using System.Text;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Features.Agencies;
using BaytReel.Core.Jobs;
using BaytReel.Core.Products;
using BaytReel.Core.Storage;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Tests.Infrastructure;
using BaytReel.Fix.Exports;
using BaytReel.Fix.Proposals;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Fix.Tests;

[Collection(FixCollection.Name)]
public sealed class ExportXlsxTests(ApiFixture fixture)
{
    private readonly BaytReelApiFactory _factory = fixture.Factory;

    private async Task<byte[]> BuildAsync(Guid agencyId, Guid exportId, string extension)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agencyId);
        await scope.ServiceProvider.GetRequiredService<BuildExportHandler>()
            .HandleAsync(new BuildFixExport(exportId), new JobContext(Guid.NewGuid(), BuildExportHandler.JobType, agencyId, 1, 3), default);
        var key = StorageKeys.For(agencyId, "fix", "exports", $"{exportId:N}.{extension}");
        await using var stream = await scope.ServiceProvider.GetRequiredService<IObjectStorage>().OpenReadAsync(key, default);
        using var copy = new MemoryStream();
        await stream!.CopyToAsync(copy);
        return copy.ToArray();
    }

    private static string Entry(ZipArchive zip, string name)
    {
        using var reader = new StreamReader(zip.GetEntry(name)!.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private async Task SetRefPatternAsync(Guid agencyId, string pattern)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agencyId);
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        var profile = await db.AgencyProfiles.SingleOrDefaultAsync();
        if (profile is null)
        {
            profile = new AgencyProfile { AgencyId = agencyId };
            db.AgencyProfiles.Add(profile);
        }

        profile.RefPattern = pattern;
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task AnXlsxExport_HasASheetOfChanges_InArabicRightToLeft()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var (_, title, _) = await _factory.SeedFixAsync(agency.Id, "XL1001");
        (await agency.Owner.PostAsJsonAsync($"/api/fix/findings/{title}/decision", new { action = "edit", value = "=1+1 sea view" })).EnsureSuccessStatusCode();
        await (await agency.Owner.PostAsJsonAsync("/api/fix/exports", new { language = "ar", format = "pdf" })).AssertValidationErrorAsync("format", ValidationCodes.Unsupported);
        await (await agency.Owner.PostAsJsonAsync("/api/fix/exports", new { language = "ar", format = "xlsx", byAgent = true }))
            .AssertValidationErrorAsync("byAgent", ValidationCodes.NotAllowed);

        var export = await (await agency.Owner.PostAsJsonAsync("/api/fix/exports", new { language = "ar", format = "xlsx" }))
            .Content.ReadFromJsonAsync<ExportResponse>(JsonDefaults.Options);
        Assert.Equal(("xlsx", false), (export!.Format, export.ByAgent));

        using var zip = new ZipArchive(new MemoryStream(await BuildAsync(agency.Id, export.Id, "xlsx")));
        Assert.Contains("التعديلات", Entry(zip, "xl/workbook.xml"));
        var sheet = Entry(zip, "xl/worksheets/sheet1.xml");
        Assert.Contains("rightToLeft=\"1\"", sheet);
        Assert.Contains("XL1001", sheet);
        // Inline text, never a formula.
        Assert.Contains("<t xml:space=\"preserve\">=1+1 sea view</t>", sheet);
        Assert.DoesNotContain("<f>", sheet);
        Assert.Null(zip.GetEntry("xl/worksheets/sheet2.xml"));

        var download = await agency.Owner.GetFromJsonAsync<DownloadResponse>($"/api/fix/exports/{export.Id}/download", JsonDefaults.Options);
        Assert.EndsWith(".xlsx", download!.FileName);
    }

    [Fact]
    public async Task AnExportByAgent_IsAZipWithOneFilePerAgent()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        await SetRefPatternAsync(agency.Id, @"^(?<agent>[A-Z]{2})\d{4}$");
        foreach (var reference in new[] { "CD1001", "RH1002", "RH1003", "x-9" })
        {
            var (_, title, _) = await _factory.SeedFixAsync(agency.Id, reference);
            (await agency.Owner.PostAsJsonAsync($"/api/fix/findings/{title}/decision", new { action = "approve" })).EnsureSuccessStatusCode();
        }

        var overview = await agency.Owner.GetFromJsonAsync<ExportsOverview>("/api/fix/exports", JsonDefaults.Options);
        Assert.True(overview!.AgentsInRefs);

        var export = await (await agency.Owner.PostAsJsonAsync("/api/fix/exports", new { language = "en", format = "csv", byAgent = true }))
            .Content.ReadFromJsonAsync<ExportResponse>(JsonDefaults.Options);
        using var zip = new ZipArchive(new MemoryStream(await BuildAsync(agency.Id, export!.Id, "zip")));

        Assert.Equal(["baytreel-fix-CD.csv", "baytreel-fix-RH.csv", "baytreel-fix-no-agent.csv"], zip.Entries.Select(e => e.Name));
        var rh = Entry(zip, "baytreel-fix-RH.csv");
        Assert.Contains("RH1002", rh);
        Assert.Contains("RH1003", rh);
        Assert.DoesNotContain("CD1001", rh);
        Assert.Contains("X-9", Entry(zip, "baytreel-fix-no-agent.csv"));

        var download = await agency.Owner.GetFromJsonAsync<DownloadResponse>($"/api/fix/exports/{export.Id}/download", JsonDefaults.Options);
        Assert.EndsWith(".zip", download!.FileName);
    }

    [Fact]
    public void DuplicatesToTakeDown_GetTheirOwnSheet_WithTheListingToKeep()
    {
        var now = DateTimeOffset.UtcNow;
        var rows = new List<ExportRow>
        {
            new("CD1001", "https://agency.example/p/CD1001", "title", "OLD", "New title", "title_format", ProposalStatus.Approved, null, "Rana", now),
            new("CD1002", "https://agency.example/p/CD1002", "status", null, "removed", "near_duplicate", ProposalStatus.Approved, "CD1001", "Rana", now),
        };

        using var zip = new ZipArchive(new MemoryStream(ExportXlsx.Write(rows, "en")));

        Assert.Contains("name=\"Take down\"", Entry(zip, "xl/workbook.xml"));
        Assert.DoesNotContain("CD1002", Entry(zip, "xl/worksheets/sheet1.xml"));
        var takeDown = Entry(zip, "xl/worksheets/sheet2.xml");
        Assert.Contains("Keep instead", takeDown);
        Assert.Contains("CD1002", takeDown);
        Assert.Contains("CD1001", takeDown);
        Assert.DoesNotContain("rightToLeft", takeDown);
        Assert.Equal("AA", Xlsx.Column(26));
    }
}
