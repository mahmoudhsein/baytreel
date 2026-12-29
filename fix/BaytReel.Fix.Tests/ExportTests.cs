using System.Net;
using System.Net.Http.Json;
using System.Text;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Jobs;
using BaytReel.Core.Products;
using BaytReel.Core.Storage;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Tests.Infrastructure;
using BaytReel.Fix.Data;
using BaytReel.Fix.Exports;
using BaytReel.Fix.Proposals;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Fix.Tests;

[Collection(FixCollection.Name)]
public sealed class ExportTests(ApiFixture fixture)
{
    private readonly BaytReelApiFactory _factory = fixture.Factory;

    private async Task RunExportJobAsync(Guid agencyId, Guid exportId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agencyId);
        var handler = scope.ServiceProvider.GetRequiredService<BuildExportHandler>();
        var context = new JobContext(Guid.NewGuid(), BuildExportHandler.JobType, agencyId, 1, 3);
        await handler.HandleAsync(new BuildFixExport(exportId), context, default);
        await handler.HandleAsync(new BuildFixExport(exportId), context, default); // a second run is harmless
    }

    private async Task<string> ReadFileAsync(Guid agencyId, Guid exportId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agencyId);
        var key = StorageKeys.For(agencyId, "fix", "exports", $"{exportId:N}.csv");
        await using var stream = await scope.ServiceProvider.GetRequiredService<IObjectStorage>().OpenReadAsync(key, default);
        using var reader = new MemoryStream();
        await stream!.CopyToAsync(reader);
        var bytes = reader.ToArray();
        Assert.Equal(Encoding.UTF8.GetPreamble(), bytes[..3]);
        return Encoding.UTF8.GetString(bytes[3..]);
    }

    [Fact]
    public async Task Export_CarriesApprovedAndEditedFixes_Once_AndLocksThem()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var (_, title, outdated) = await _factory.SeedFixAsync(agency.Id, "EX1001");
        var (_, editedTitle, followUp) = await _factory.SeedFixAsync(agency.Id, "EX1002");
        (await agency.Owner.PostAsJsonAsync($"/api/fix/findings/{title}/decision", new { action = "approve" })).EnsureSuccessStatusCode();
        (await agency.Owner.PostAsJsonAsync($"/api/fix/findings/{outdated}/decision", new { action = "reject", reason = "Still available" })).EnsureSuccessStatusCode();
        (await agency.Owner.PostAsJsonAsync($"/api/fix/findings/{editedTitle}/decision", new { action = "edit", value = "=HYPERLINK(\"x\"), sea view" })).EnsureSuccessStatusCode();
        (await agency.Owner.PostAsJsonAsync($"/api/fix/findings/{followUp}/decision", new { action = "approve" })).EnsureSuccessStatusCode();

        var before = await agency.Owner.GetFromJsonAsync<ExportsOverview>("/api/fix/exports", JsonDefaults.Options);
        Assert.Equal(3, before!.Waiting);
        // What the export would carry, listed before anyone presses Export; teammates can look too.
        var pending = await (await _factory.AddMemberAsync(agency)).GetFromJsonAsync<PendingFixes>("/api/fix/exports/pending", JsonDefaults.Options);
        Assert.Equal(3, pending!.Total);
        Assert.Equal(["EX1001", "EX1002", "EX1002"], pending.Items.Select(i => i.Ref));
        Assert.Contains(pending.Items, i => i is { Status: ProposalStatus.Edited, Field: "title", NewValue: "=HYPERLINK(\"x\"), sea view" });
        Assert.DoesNotContain(pending.Items, i => i.FindingId == outdated);
        var other = await _factory.CreateAgencyAsync(Product.Fix);
        Assert.Equal(0, (await other.Owner.GetFromJsonAsync<PendingFixes>("/api/fix/exports/pending", JsonDefaults.Options))!.Total);

        var response = await agency.Owner.PostAsJsonAsync("/api/fix/exports", new { language = "en" });
        var export = (await response.Content.ReadFromJsonAsync<ExportResponse>(JsonDefaults.Options))!;
        Assert.Equal((FixExportStatus.Pending, 3), (export.Status, export.Rows));
        await (await agency.Owner.PostAsJsonAsync("/api/fix/exports", new { })).AssertProblemAsync(HttpStatusCode.Conflict, FixErrorCodes.NothingToExport);

        // Not ready yet: nothing to download.
        await (await agency.Owner.GetAsync($"/api/fix/exports/{export.Id}/download")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await RunExportJobAsync(agency.Id, export.Id);

        var after = await agency.Owner.GetFromJsonAsync<ExportsOverview>("/api/fix/exports", JsonDefaults.Options);
        Assert.Equal(0, after!.Waiting);
        Assert.Equal(0, (await agency.Owner.GetFromJsonAsync<PendingFixes>("/api/fix/exports/pending", JsonDefaults.Options))!.Total);
        Assert.Equal(FixExportStatus.Ready, Assert.Single(after.Items).Status);

        var csv = await ReadFileAsync(agency.Id, export.Id);
        var lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("REF,Link,Field,Current value,New value,Check,Decision,Note,Decided by,Decided on", lines[0]);
        Assert.Equal(4, lines.Length);
        Assert.Contains("EX1001,https://agency.example/p/EX1001,title,APARTMENT/SALE/ACHRAFIEH,Apartment for sale in Achrafieh,title format,Approved", csv);
        // The reviewer's text is untrusted: no spreadsheet formula, quoted because of the comma.
        Assert.Contains("\"'=HYPERLINK(\"\"x\"\"), sea view\",title format,Edited", csv);
        Assert.Contains(",possibly outdated,Check and follow up,", csv);
        Assert.DoesNotContain("Still available", csv);

        // Everyone in the agency can download; the link is short-lived and signed.
        var viewer = await _factory.AddMemberAsync(agency);
        var download = await viewer.GetFromJsonAsync<DownloadResponse>($"/api/fix/exports/{export.Id}/download", JsonDefaults.Options);
        Assert.Contains("X-Amz-Signature", download!.Url);
        Assert.EndsWith(".csv", download.FileName);
        using var http = new HttpClient();
        using var file = await http.GetAsync(download.Url);
        Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        Assert.Equal(download.FileName, file.Content.Headers.ContentDisposition?.FileName?.Trim('"'));

        // Exported decisions are final here.
        await (await agency.Owner.DeleteAsync($"/api/fix/findings/{title}/decision")).AssertProblemAsync(HttpStatusCode.Conflict, FixErrorCodes.AlreadyExported);
        await (await agency.Owner.PostAsJsonAsync($"/api/fix/findings/{title}/decision", new { action = "reject" })).AssertProblemAsync(HttpStatusCode.Conflict, FixErrorCodes.AlreadyExported);
        var proposals = await agency.Owner.GetFromJsonAsync<List<ProposalResponse>>($"/api/fix/listings/{(await ListingOfAsync(agency.Id, title))}/proposals", JsonDefaults.Options);
        Assert.True(proposals!.Single(p => p.FindingId == title).Exported);
        Assert.False(proposals!.Single(p => p.FindingId == outdated).Exported);

        await using var scope = _factory.Services.CreateAsyncScope();
        await using var db = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create();
        var actions = await db.AuditLog.Where(a => a.AgencyId == agency.Id && a.Action.StartsWith("fix.export")).Select(a => a.Action).ToListAsync();
        Assert.Equal(["fix.export_downloaded", "fix.export_requested"], actions.Order());
    }

    [Fact]
    public async Task Export_InArabic_AndAnotherAgencyGetsNotFound()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var (_, title, _) = await _factory.SeedFixAsync(agency.Id, "EX2001");
        (await agency.Owner.PostAsJsonAsync($"/api/fix/findings/{title}/decision", new { action = "approve" })).EnsureSuccessStatusCode();
        var export = (await (await agency.Owner.PostAsJsonAsync("/api/fix/exports", new { language = "ar" })).Content.ReadFromJsonAsync<ExportResponse>(JsonDefaults.Options))!;
        await RunExportJobAsync(agency.Id, export.Id);

        var csv = await ReadFileAsync(agency.Id, export.Id);
        Assert.StartsWith("المرجع,الرابط", csv);
        Assert.Contains("موافَق عليه", csv);

        var other = await _factory.CreateAgencyAsync(Product.Fix);
        await (await other.Owner.GetAsync($"/api/fix/exports/{export.Id}/download")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        Assert.Empty((await other.Owner.GetFromJsonAsync<ExportsOverview>("/api/fix/exports", JsonDefaults.Options))!.Items);
        var withoutFix = await _factory.CreateAgencyAsync();
        await (await withoutFix.Owner.GetAsync("/api/fix/exports")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }

    [Fact]
    public async Task AFailedExport_ReleasesItsFixesForAnotherExport_OnlyAfterTheLastAttempt()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var (_, title, _) = await _factory.SeedFixAsync(agency.Id, "EX3001");
        (await agency.Owner.PostAsJsonAsync($"/api/fix/findings/{title}/decision", new { action = "approve" })).EnsureSuccessStatusCode();
        var export = (await (await agency.Owner.PostAsJsonAsync("/api/fix/exports", new { })).Content.ReadFromJsonAsync<ExportResponse>(JsonDefaults.Options))!;

        async Task FailAsync(int attempt)
        {
            await using var scope = _factory.Services.CreateAsyncScope();
            var services = scope.ServiceProvider;
            services.GetRequiredService<TenantContext>().SetAgency(agency.Id);
            var handler = new BuildExportHandler(services.GetRequiredService<CoreDbContext>(),
                services.GetRequiredService<FixDbContext>(), new UnavailableStorage(),
                services.GetRequiredService<ITenantContext>(), services.GetRequiredService<TimeProvider>());
            await Assert.ThrowsAsync<IOException>(() => handler.HandleAsync(new BuildFixExport(export.Id),
                new JobContext(Guid.NewGuid(), BuildExportHandler.JobType, agency.Id, attempt, 3), default));
        }

        await FailAsync(1);
        var overview = (await agency.Owner.GetFromJsonAsync<ExportsOverview>("/api/fix/exports", JsonDefaults.Options))!;
        Assert.Equal((0, FixExportStatus.Pending), (overview.Waiting, Assert.Single(overview.Items).Status));

        await FailAsync(3);
        overview = (await agency.Owner.GetFromJsonAsync<ExportsOverview>("/api/fix/exports", JsonDefaults.Options))!;
        Assert.Equal((1, FixExportStatus.Failed), (overview.Waiting, Assert.Single(overview.Items).Status));
        var pending = (await agency.Owner.GetFromJsonAsync<PendingFixes>("/api/fix/exports/pending", JsonDefaults.Options))!;
        Assert.Equal(title, Assert.Single(pending.Items).FindingId);
        await (await agency.Owner.GetAsync($"/api/fix/exports/{export.Id}/download"))
            .AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);

        var retry = (await (await agency.Owner.PostAsJsonAsync("/api/fix/exports", new { })).Content.ReadFromJsonAsync<ExportResponse>(JsonDefaults.Options))!;
        Assert.NotEqual(export.Id, retry.Id);
        await RunExportJobAsync(agency.Id, retry.Id);
        await RunExportJobAsync(agency.Id, export.Id); // a stale job cannot revive the failed export
        overview = (await agency.Owner.GetFromJsonAsync<ExportsOverview>("/api/fix/exports", JsonDefaults.Options))!;
        Assert.Equal(0, overview.Waiting);
        Assert.Equal(FixExportStatus.Failed, Assert.Single(overview.Items, e => e.Id == export.Id).Status);
        Assert.Equal(FixExportStatus.Ready, Assert.Single(overview.Items, e => e.Id == retry.Id).Status);
        Assert.Contains("EX3001", await ReadFileAsync(agency.Id, retry.Id));
    }

    [Fact]
    public async Task AnOlderFailedExport_WithLockedFixes_CanBeExportedAgain()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var (_, title, _) = await _factory.SeedFixAsync(agency.Id, "EX3003");
        (await agency.Owner.PostAsJsonAsync($"/api/fix/findings/{title}/decision", new { action = "approve" })).EnsureSuccessStatusCode();
        var export = (await (await agency.Owner.PostAsJsonAsync("/api/fix/exports", new { })).Content.ReadFromJsonAsync<ExportResponse>(JsonDefaults.Options))!;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agency.Id);
            var db = scope.ServiceProvider.GetRequiredService<FixDbContext>();
            // Before this fix a worker could mark the export failed without releasing its proposals.
            await db.Exports.Where(e => e.Id == export.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, FixExportStatus.Failed));
        }

        var preview = (await agency.Owner.GetFromJsonAsync<PendingFixes>("/api/fix/exports/pending", JsonDefaults.Options))!;
        Assert.Equal(title, Assert.Single(preview.Items).FindingId);
        var retry = (await (await agency.Owner.PostAsJsonAsync("/api/fix/exports", new { })).Content.ReadFromJsonAsync<ExportResponse>(JsonDefaults.Options))!;
        await RunExportJobAsync(agency.Id, retry.Id);
        Assert.Contains("EX3003", await ReadFileAsync(agency.Id, retry.Id));
    }

    private sealed class UnavailableStorage : IObjectStorage
    {
        public Task PutAsync(string key, Stream content, string contentType, CancellationToken cancellationToken) =>
            Task.FromException(new IOException("Storage is unavailable."));
        public string PresignPut(string key, string contentType) => throw new NotSupportedException();
        public string PresignGet(string key, string? downloadName = null) => throw new NotSupportedException();
        public Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<long?> GetSizeAsync(string key, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task DeleteAsync(IEnumerable<string> keys, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData("en", "Check and follow up")]
    [InlineData("ar", "للتحقّق والمتابعة")]
    public void FollowUpWithAFieldButNoProposedValue_IsNotAnApprovedFieldReplacement(string language, string expected)
    {
        var row = new ExportRow("EX3002", null, "attributes.floor", null, null, "missing_field",
            ProposalStatus.Approved, null, "Rana", DateTimeOffset.UtcNow);
        Assert.Equal(expected, ExportCsv.Cells(row, language)[6]);
    }

    [Fact]
    public void Cells_AreQuoted_AndFormulasDefused()
    {
        Assert.Equal("", ExportCsv.Cell(null));
        Assert.Equal("plain", ExportCsv.Cell("plain"));
        Assert.Equal("\"a,b\"", ExportCsv.Cell("a,b"));
        Assert.Equal("\"line\nbreak\"", ExportCsv.Cell("line\nbreak"));
        Assert.Equal("'+961 1 234", ExportCsv.Cell("+961 1 234"));
        Assert.Equal("'@SUM(A1)", ExportCsv.Cell("@SUM(A1)"));
    }

    private async Task<Guid> ListingOfAsync(Guid agencyId, Guid findingId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        await using var db = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create();
        return await db.Findings.Where(f => f.AgencyId == agencyId && f.Id == findingId).Select(f => f.ListingId).SingleAsync();
    }
}
