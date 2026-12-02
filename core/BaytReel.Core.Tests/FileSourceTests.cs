using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Features.Admin;
using BaytReel.Core.Features.Sources;
using BaytReel.Core.Listings;
using BaytReel.Core.Sources;
using BaytReel.Core.Storage;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Core.Tests;

[Collection(ApiCollection.Name)]
public sealed class FileSourceTests(ApiFixture fixture) : IAsyncLifetime
{
    // Its own factory: the syncs move the clock.
    private readonly BaytReelApiFactory _factory = fixture.CreateFactory();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    private static string Header(bool complete = true, int? expected = null) =>
        JsonSerializer.Serialize(new { format = ImportHeader.FormatV1, complete, expected }, JsonDefaults.Options);

    private static string Row(int id, string price = "USD 250,000") => JsonSerializer.Serialize(new
    {
        externalId = id.ToString(),
        url = $"https://agency.example/property/{id}",
        @ref = $"CD{id:000000}",
        dealType = id % 2 == 0 ? "Rental" : "Sale",
        category = "Apartment",
        title = $"Apartment {id}",
        description = "Bright flat.",
        price,
        location = "Achrafieh, Beirut",
        photos = new[] { $"https://cdn.example/{id}/1.jpg", "not a url" },
        attributes = new Dictionary<string, object?> { ["bedrooms"] = "3", ["size_sqm"] = "1,250", ["owner_phone"] = "03 123 456", ["bathrooms"] = null },
        ownerName = "never read",
    }, JsonDefaults.Options);

    private static string File(string header, IEnumerable<string> rows) => string.Join('\n', rows.Prepend(header)) + "\n";

    private async Task<(TestAgency Agency, Guid SourceId)> CreateFileSourceAsync()
    {
        var agency = await _factory.CreateAgencyAsync();
        var admin = await _factory.AdminClientAsync();
        var created = await admin.PostAsJsonAsync($"/api/admin/agencies/{agency.Id}/sources",
            new { name = "Listings file", kind = "file", config = new { dealTypeMap = new { Rental = "rent", Sale = "sale" } } });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var source = (await created.Content.ReadFromJsonAsync<SourceHealthResponse>(JsonDefaults.Options))!;
        return (agency, source.Id);
    }

    private async Task<HttpResponseMessage> UploadAsync(Guid sourceId, string content, string? fileName = null)
    {
        var admin = await _factory.AdminClientAsync();
        var start = await admin.PostAsync($"/api/admin/sources/{sourceId}/file", null);
        start.EnsureSuccessStatusCode();
        var upload = (await start.Content.ReadFromJsonAsync<FileUploadResponse>(JsonDefaults.Options))!;

        using var http = new HttpClient();
        var put = new ByteArrayContent(Encoding.UTF8.GetBytes(content));
        put.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(upload.ContentType);
        (await http.PutAsync(upload.UploadUrl, put)).EnsureSuccessStatusCode();

        return await admin.PostAsJsonAsync($"/api/admin/sources/{sourceId}/file/complete", new { key = upload.Key, fileName });
    }

    private async Task<SyncRun> SyncAsync(Guid agencyId, Guid sourceId)
    {
        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        await using var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agencyId);
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        var source = await db.ListingSources.AsNoTracking().SingleAsync(s => s.Id == sourceId);
        return await scope.ServiceProvider.GetRequiredService<SyncRunner>().RunAsync(source, null, default);
    }

    private async Task<T> QueryAsync<T>(Guid agencyId, Func<CoreDbContext, Task<T>> query)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agencyId);
        return await query(scope.ServiceProvider.GetRequiredService<CoreDbContext>());
    }

    [Fact]
    public async Task UploadedFile_IsSynced_LikeAnyOtherSource()
    {
        var (agency, sourceId) = await CreateFileSourceAsync();

        var admin = await _factory.AdminClientAsync();
        await (await admin.PostAsync($"/api/admin/sources/{sourceId}/sync", null)).AssertProblemAsync(HttpStatusCode.Conflict, SourceErrorCodes.NoFile);

        var complete = await UploadAsync(sourceId, File(Header(expected: 4), Enumerable.Range(1, 4).Select(i => Row(i))), @"C:\exports\confidence.jsonl");
        Assert.Equal(HttpStatusCode.Accepted, complete.StatusCode);

        // No nightly schedule for a file source, and the upload only stores the file: Sync now runs it.
        Assert.False(await QueryAsync(agency.Id, db => db.Schedules.AnyAsync(s => s.Name == $"sync:{sourceId:N}")));
        Assert.False(await QueryAsync(agency.Id, db => db.Jobs.AnyAsync(j => j.Type == SyncRunner.JobType)));
        Assert.Equal(HttpStatusCode.Accepted, (await admin.PostAsync($"/api/admin/sources/{sourceId}/sync", null)).StatusCode);
        Assert.True(await QueryAsync(agency.Id, db => db.Jobs.AnyAsync(j => j.Type == SyncRunner.JobType)));

        // A new file can't replace the one a queued sync is about to read.
        await (await UploadAsync(sourceId, File(Header(), [Row(1)]))).AssertProblemAsync(HttpStatusCode.Conflict, SourceErrorCodes.SyncAlreadyQueued);

        var run = await SyncAsync(agency.Id, sourceId);

        Assert.Equal(SyncRunStatus.Complete, run.Status);
        Assert.Equal((4, 4, 0), (run.Found, run.Created, run.FailedPages));
        var listing = await QueryAsync(agency.Id, db => db.Listings.Include(l => l.Photos).SingleAsync(l => l.Ref == "CD000002"));
        Assert.Equal(("rent", 250_000L, PricePeriod.Monthly), (listing.DealType, listing.PriceAmount!.Value, listing.PricePeriod));
        Assert.Equal(1250, listing.Attributes["size_sqm"].GetInt64());
        Assert.False(listing.Attributes.ContainsKey("owner_phone"));
        Assert.Equal(["https://cdn.example/2/1.jpg"], listing.Photos.Select(p => p.SourceUrl));

        var health = await agency.Owner.GetFromJsonAsync<List<SourceHealthResponse>>("/api/sources", JsonDefaults.Options);
        var file = Assert.Single(health!);
        Assert.NotNull(file.FileUploadedAt);
        Assert.Equal("confidence.jsonl", file.FileName);
    }

    [Fact]
    public async Task NewFile_ReplacesTheOldOne_AndOnlyCompleteFilesCountTowardRemoval()
    {
        var (agency, sourceId) = await CreateFileSourceAsync();
        await UploadAsync(sourceId, File(Header(), Enumerable.Range(1, 4).Select(i => Row(i))));
        var firstKey = (await QueryAsync(agency.Id, db => db.ListingSources.SingleAsync(s => s.Id == sourceId))).CurrentFileKey!;
        await SyncAsync(agency.Id, sourceId);

        // A sample (complete: false) updates what it holds but never removes anything.
        (await UploadAsync(sourceId, File(Header(complete: false), [Row(1, "USD 240,000")]))).EnsureSuccessStatusCode();
        var partial = await SyncAsync(agency.Id, sourceId);
        Assert.Equal(SyncRunStatus.Incomplete, partial.Status);
        Assert.Contains("fatal:file_partial", partial.IncompleteReasons);
        Assert.Equal(1, partial.Updated);
        Assert.Equal(0, partial.MarkedPossiblyRemoved);

        var storage = _factory.Services.GetRequiredService<S3Store>();
        Assert.Null(await storage.GetSizeAsync(firstKey, default));

        // Two complete files without listing 4 mark it possibly removed.
        await UploadAsync(sourceId, File(Header(), Enumerable.Range(1, 3).Select(i => Row(i))));
        await SyncAsync(agency.Id, sourceId);
        var second = await SyncAsync(agency.Id, sourceId);
        Assert.Equal(1, second.MarkedPossiblyRemoved);
    }

    [Fact]
    public async Task ShortFiles_AndUnreadableRows_MakeTheRunIncomplete()
    {
        var (agency, sourceId) = await CreateFileSourceAsync();

        await UploadAsync(sourceId, File(Header(expected: 10), Enumerable.Range(1, 4).Select(i => Row(i))));
        var shortRun = await SyncAsync(agency.Id, sourceId);
        Assert.Contains("fatal:file_short", shortRun.IncompleteReasons);
        Assert.Equal(4, shortRun.Created);

        var rows = Enumerable.Range(1, 4).Select(i => Row(i))
            .Append(JsonSerializer.Serialize(new { externalId = "9", url = "https://agency.example/property/9", error = "Timeout 20000ms exceeded" }))
            .Append("{ not json")
            .Append(Row(2));
        await UploadAsync(sourceId, File(Header(), rows));
        var run = await SyncAsync(agency.Id, sourceId);
        Assert.Equal(SyncRunStatus.Incomplete, run.Status);
        Assert.Contains("failed_pages", run.IncompleteReasons);
        Assert.Equal(3, run.FailedPages);
        var failed = await QueryAsync(agency.Id, db => db.Set<SyncRun>().Where(r => r.Id == run.Id).Select(r => r.FailedUrls).SingleAsync());
        Assert.Contains("https://agency.example/property/9 producer_timeout", failed);
        Assert.Contains(failed, f => f.EndsWith("duplicate_external_id"));
    }

    [Fact]
    public async Task Upload_IsRefused_WhenTheFileIsNotAnImport()
    {
        var (agency, sourceId) = await CreateFileSourceAsync();

        var response = await UploadAsync(sourceId, "ref,price\nCD1,100\n");

        await response.AssertProblemAsync(HttpStatusCode.BadRequest, SourceErrorCodes.FileFormat);
        Assert.Null((await QueryAsync(agency.Id, db => db.ListingSources.SingleAsync(s => s.Id == sourceId))).CurrentFileKey);
        var admin = await _factory.AdminClientAsync();
        await (await admin.PostAsJsonAsync($"/api/admin/sources/{sourceId}/file/complete", new { key = $"agencies/{Guid.NewGuid()}/imports/x/y.jsonl" }))
            .AssertValidationErrorAsync("key", ValidationCodes.NotAllowed);
    }

    [Fact]
    public async Task OnlyAdmins_UploadFiles_AndOnlyToFileSources()
    {
        var (agency, sourceId) = await CreateFileSourceAsync();
        await (await agency.Owner.PostAsync($"/api/admin/sources/{sourceId}/file", null)).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);

        var admin = await _factory.AdminClientAsync();
        var website = await admin.PostAsJsonAsync($"/api/admin/agencies/{agency.Id}/sources", new
        {
            name = "Website",
            kind = "website",
            config = new { baseUrl = "https://agency.example", allowedHosts = new[] { "agency.example" }, indexUrls = new[] { "/l?page={page}" }, listingUrlPattern = @"/p/(\d+)" },
        });
        var websiteId = (await website.Content.ReadFromJsonAsync<SourceHealthResponse>(JsonDefaults.Options))!.Id;
        await (await admin.PostAsync($"/api/admin/sources/{websiteId}/file", null)).AssertProblemAsync(HttpStatusCode.Conflict, SourceErrorCodes.NotAFileSource);
        await (await admin.PostAsync($"/api/admin/sources/{Guid.NewGuid()}/file", null)).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }
}
