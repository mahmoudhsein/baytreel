using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BaytReel.Core.Checks;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Features.Listings;
using BaytReel.Core.Listings;
using BaytReel.Core.Sources;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Tests.Infrastructure;
using BaytReel.Core.Verticals.RealEstate;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Core.Tests;

[Collection(ApiCollection.Name)]
public sealed class ListingTests(ApiFixture fixture) : IAsyncLifetime
{
    // Its own factory: these tests move the clock.
    private readonly BaytReelApiFactory _factory = fixture.CreateFactory();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    private static ListingContent Apartment(long price = 250_000, string bedrooms = "3") => new()
    {
        Ref = "#cd143282",
        DealType = "Sale",
        Category = "Apartment",
        Title = "Apartment for sale in Achrafieh",
        Description = "Bright apartment with sea view.",
        PriceAmount = price,
        PriceCurrency = "usd",
        PricePeriod = PricePeriod.Total,
        Location = "Achrafieh,  Beirut",
        Attributes = new()
        {
            ["property_type"] = JsonSerializer.SerializeToElement("Apartment"),
            ["bedrooms"] = JsonSerializer.SerializeToElement(bedrooms),
            ["size_sqm"] = JsonSerializer.SerializeToElement(180),
        },
        PhotoUrls = ["https://cdn.example.com/1.jpg", "https://cdn.example.com/2.jpg"],
    };

    private async Task<(AsyncServiceScope Scope, ListingStore Store, CoreDbContext Db)> ForAgencyAsync(Guid agencyId)
    {
        var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agencyId);
        return (scope, scope.ServiceProvider.GetRequiredService<ListingStore>(), scope.ServiceProvider.GetRequiredService<CoreDbContext>());
    }

    private static async Task<ListingSource> AddSourceAsync(CoreDbContext db, string name = "Website")
    {
        var source = new ListingSource { Id = Guid.NewGuid(), Kind = ListingSourceKind.Website, Name = name, CreatedAt = DateTimeOffset.UtcNow };
        db.ListingSources.Add(source);
        await db.SaveChangesAsync();
        return source;
    }

    [Fact]
    public async Task NewItem_CreatesTheListing_Normalized_WithAFirstVersion()
    {
        var agency = await _factory.CreateAgencyAsync();
        var (scope, store, db) = await ForAgencyAsync(agency.Id);
        await using var _ = scope;
        var source = await AddSourceAsync(db);

        var result = await store.UpsertFromSourceAsync(source, new SourceItem("50272", "https://agency.example/property/50272", "raw1", Apartment()), default);

        Assert.Equal(UpsertOutcome.Created, result.Outcome);
        Assert.Empty(result.Problems);
        var listing = await db.Listings.Include(l => l.Photos).SingleAsync(l => l.Id == result.ListingId);
        Assert.Equal(("CD143282", "sale", "USD", "Achrafieh, Beirut"), (listing.Ref, listing.DealType, listing.PriceCurrency, listing.Location));
        Assert.Equal(RealEstateVertical.VerticalId, listing.Vertical);
        Assert.Equal("apartment", listing.Attributes["property_type"].GetString());
        Assert.Equal(3, listing.Attributes["bedrooms"].GetInt64());
        Assert.Equal(["https://cdn.example.com/1.jpg", "https://cdn.example.com/2.jpg"], listing.Photos.OrderBy(p => p.Position).Select(p => p.SourceUrl));
        var version = await db.ListingVersions.SingleAsync(v => v.ListingId == listing.Id);
        Assert.Equal((ListingActor.Sync, (Guid?)source.Id, (JsonDocument?)null), (version.ActorType, version.SourceId, version.Before));
    }

    [Fact]
    public async Task SameContentAgain_WritesNoVersion_ChangedPrice_WritesOneWithTheChangedField()
    {
        var agency = await _factory.CreateAgencyAsync();
        var (scope, store, db) = await ForAgencyAsync(agency.Id);
        await using var _ = scope;
        var source = await AddSourceAsync(db);
        var first = await store.UpsertFromSourceAsync(source, new SourceItem("50272", null, null, Apartment()), default);

        _factory.Time.Advance(TimeSpan.FromMinutes(1));
        var again = await store.UpsertFromSourceAsync(source, new SourceItem("50272", null, null, Apartment()), default);
        var changed = await store.UpsertFromSourceAsync(source, new SourceItem("50272", null, null, Apartment(price: 240_000)), default);

        Assert.Equal(UpsertOutcome.Unchanged, again.Outcome);
        Assert.Equal(UpsertOutcome.Updated, changed.Outcome);
        Assert.Equal(first.ListingId, changed.ListingId);
        var versions = await db.ListingVersions.Where(v => v.ListingId == first.ListingId).OrderBy(v => v.ChangedAt).ThenBy(v => v.Id).ToListAsync();
        Assert.Equal(2, versions.Count);
        Assert.Equal(["price_amount"], versions[1].ChangedFields);
        Assert.Equal(250_000, versions[1].Before!.RootElement.GetProperty("content").GetProperty("priceAmount").GetInt64());
    }

    [Fact]
    public async Task InvalidValues_AreDroppedAndReported()
    {
        var agency = await _factory.CreateAgencyAsync();
        var (scope, store, db) = await ForAgencyAsync(agency.Id);
        await using var _ = scope;
        var source = await AddSourceAsync(db);
        var content = Apartment(bedrooms: "three") with { DealType = "lease" };
        content.Attributes["owner_phone"] = JsonSerializer.SerializeToElement("+96170000000");

        var result = await store.UpsertFromSourceAsync(source, new SourceItem("1", null, null, content), default);

        Assert.Equal(
            [("bedrooms", "invalid_value"), ("deal_type", "invalid_value"), ("owner_phone", "unknown_attribute")],
            result.Problems.Select(p => (p.Name, p.Code)).Order());
        var listing = await db.Listings.SingleAsync(l => l.Id == result.ListingId);
        Assert.False(listing.Attributes.ContainsKey("bedrooms"));
        Assert.False(listing.Attributes.ContainsKey("owner_phone"));
        Assert.Null(listing.DealType);
    }

    [Fact]
    public async Task SecondSource_WithTheSameRef_LinksToTheSameListing()
    {
        var agency = await _factory.CreateAgencyAsync();
        var (scope, store, db) = await ForAgencyAsync(agency.Id);
        await using var _ = scope;
        var website = await AddSourceAsync(db, "Website");
        var file = await AddSourceAsync(db, "Spreadsheet");

        var fromSite = await store.UpsertFromSourceAsync(website, new SourceItem("50272", null, null, Apartment()), default);
        var fromFile = await store.UpsertFromSourceAsync(file, new SourceItem("row-7", null, null, Apartment()), default);

        Assert.Equal(fromSite.ListingId, fromFile.ListingId);
        Assert.Equal(UpsertOutcome.Unchanged, fromFile.Outcome);
        Assert.Equal(2, await db.SourceListings.CountAsync(s => s.ListingId == fromSite.ListingId));
    }

    [Fact]
    public async Task PossiblyRemovedListing_SeenAgain_IsActiveWithAStatusVersion()
    {
        var agency = await _factory.CreateAgencyAsync();
        var (scope, store, db) = await ForAgencyAsync(agency.Id);
        await using var _ = scope;
        var source = await AddSourceAsync(db);
        var created = await store.UpsertFromSourceAsync(source, new SourceItem("9", null, null, Apartment()), default);
        await db.Listings.Where(l => l.Id == created.ListingId).ExecuteUpdateAsync(u => u.SetProperty(l => l.Status, ListingStatus.PossiblyRemoved));
        db.ChangeTracker.Clear();
        _factory.Time.Advance(TimeSpan.FromMinutes(1));

        var seen = await store.UpsertFromSourceAsync(source, new SourceItem("9", null, null, Apartment()), default);

        Assert.Equal(UpsertOutcome.Updated, seen.Outcome);
        Assert.Equal(ListingStatus.Active, (await db.Listings.AsNoTracking().SingleAsync(l => l.Id == created.ListingId)).Status);
        var last = await db.ListingVersions.Where(v => v.ListingId == created.ListingId).OrderByDescending(v => v.ChangedAt).ThenByDescending(v => v.Id).FirstAsync();
        Assert.Equal(["status"], last.ChangedFields);
    }

    [Fact]
    public async Task Endpoints_ShowTheAgencysListings_AnotherAgencyGets404()
    {
        var agency = await _factory.CreateAgencyAsync();
        var other = await _factory.CreateAgencyAsync();
        Guid id;
        {
            var (scope, store, db) = await ForAgencyAsync(agency.Id);
            await using var _ = scope;
            var source = await AddSourceAsync(db);
            id = (await store.UpsertFromSourceAsync(source, new SourceItem("50272", null, null, Apartment()), default)).ListingId;
        }

        var viewer = await _factory.AddMemberAsync(agency);
        var page = await viewer.GetFromJsonAsync<ListingPage>("/api/listings?ref=cd1432", JsonDefaults.Options);
        Assert.Equal(id, Assert.Single(page!.Items).Id);
        var detail = await viewer.GetFromJsonAsync<ListingDetail>($"/api/listings/{id}", JsonDefaults.Options);
        Assert.Equal(180, detail!.Attributes["size_sqm"].GetInt64());
        var versions = await viewer.GetFromJsonAsync<List<ListingVersionResponse>>($"/api/listings/{id}/versions", JsonDefaults.Options);
        Assert.Single(versions!);

        Assert.Equal(HttpStatusCode.NotFound, (await other.Owner.GetAsync($"/api/listings/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Owner.GetAsync($"/api/listings/{id}/versions")).StatusCode);
        Assert.Empty((await other.Owner.GetFromJsonAsync<ListingPage>("/api/listings", JsonDefaults.Options))!.Items);
        Assert.Equal(HttpStatusCode.BadRequest, (await viewer.GetAsync("/api/listings?status=sold")).StatusCode);
    }

    [Fact]
    public async Task List_FiltersByDealTypeAndOpenFindings_DetailLinksTheSourcePage()
    {
        var agency = await _factory.CreateAgencyAsync();
        Guid sale, rent;
        SyncRun lastRun;
        {
            var (scope, store, db) = await ForAgencyAsync(agency.Id);
            await using var _ = scope;
            var source = await AddSourceAsync(db);
            sale = (await store.UpsertFromSourceAsync(source, new SourceItem("1", "https://agency.example/p/1", null, Apartment()), default)).ListingId;
            var rentContent = Apartment(price: 1_200) with { Ref = "RH19950", DealType = "rent" };
            rent = (await store.UpsertFromSourceAsync(source, new SourceItem("2", null, null, rentContent), default)).ListingId;
            db.Findings.Add(new Finding
            {
                Id = Guid.NewGuid(), ListingId = sale, CheckCode = "title_format", Kind = FindingKind.Likely,
                Severity = FindingSeverity.Polish, Fingerprint = "f1", CreatedAt = DateTimeOffset.UtcNow,
            });
            db.Findings.Add(new Finding
            {
                Id = Guid.NewGuid(), ListingId = rent, CheckCode = "title_format", Kind = FindingKind.Likely,
                Severity = FindingSeverity.Polish, Fingerprint = "f2", CreatedAt = DateTimeOffset.UtcNow, Status = FindingStatus.Rejected,
            });
            var now = _factory.Time.GetUtcNow();
            // An older sync, then the most recent one, which wrote both listings.
            db.SyncRuns.Add(new SyncRun { AgencyId = agency.Id, Id = Guid.CreateVersion7(), SourceId = source.Id, StartedAt = now.AddHours(-3), FinishedAt = now.AddHours(-2), Status = SyncRunStatus.Complete });
            await db.SaveChangesAsync();
            lastRun = new SyncRun { AgencyId = agency.Id, Id = Guid.CreateVersion7(), SourceId = source.Id, StartedAt = now.AddMinutes(-1), FinishedAt = now.AddMinutes(1), Status = SyncRunStatus.Complete };
        }

        var owner = await _factory.AddMemberAsync(agency);
        async Task<List<Guid>> Ids(string query) =>
            (await owner.GetFromJsonAsync<ListingPage>($"/api/listings?{query}", JsonDefaults.Options))!.Items.Select(i => i.Id).ToList();

        Assert.Equal([rent], await Ids("dealType=rent"));
        Assert.Equal([sale], await Ids("hasFindings=true"));
        Assert.Equal([rent], await Ids("hasFindings=false"));

        // One search box: REF, title or area; wildcard characters are plain text.
        Assert.Equal([rent], await Ids("q=rh19950"));
        Assert.Equal(2, (await Ids("q=achraf")).Count);
        Assert.Equal(2, (await Ids("q=beirut")).Count);
        Assert.Empty(await Ids("q=zzz"));
        Assert.Empty(await Ids("q=%25"));

        // Changed in the last sync: the latest sync ended before the listings were written, so none yet.
        Assert.Empty(await Ids("changedInLastSync=true"));
        {
            var (scope, _, db) = await ForAgencyAsync(agency.Id);
            await using var _s = scope;
            db.SyncRuns.Add(lastRun);
            await db.SaveChangesAsync();
        }

        Assert.Equal(2, (await Ids("changedInLastSync=true")).Count);
        var page = await owner.GetFromJsonAsync<ListingPage>("/api/listings", JsonDefaults.Options);
        Assert.Equal(1, page!.Items.Single(i => i.Id == sale).OpenFindings);
        Assert.Equal("https://cdn.example.com/1.jpg", page.Items.Single(i => i.Id == sale).PhotoUrl);
        Assert.Equal(0, page.Items.Single(i => i.Id == rent).OpenFindings);

        var detail = await owner.GetFromJsonAsync<ListingDetail>($"/api/listings/{sale}", JsonDefaults.Options);
        var link = Assert.Single(detail!.Sources);
        Assert.Equal(("Website", ListingSourceKind.Website, "https://agency.example/p/1"), (link.SourceName, link.Kind, link.Url));
    }

    [Fact]
    public void Vertical_NormalizesNumbersAndChoices()
    {
        var (valid, problems) = new RealEstateVertical().Validate(new Dictionary<string, JsonElement>
        {
            ["size_sqm"] = JsonSerializer.SerializeToElement("1,250"),
            ["bedrooms"] = JsonSerializer.SerializeToElement(2.5),
            ["furnished"] = JsonSerializer.SerializeToElement("Semi furnished"),
            ["floor"] = JsonSerializer.SerializeToElement(500),
        });

        Assert.Equal(1250, valid["size_sqm"].GetInt64());
        Assert.Equal("semi_furnished", valid["furnished"].GetString());
        Assert.Equal(["bedrooms", "floor"], problems.Select(p => p.Name).Order());
    }
}
