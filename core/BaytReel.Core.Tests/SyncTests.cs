using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Features.Admin;
using BaytReel.Core.Features.Sources;
using BaytReel.Core.Checks;
using BaytReel.Core.Jobs;
using BaytReel.Core.Listings;
using BaytReel.Core.Sources;
using BaytReel.Core.Storage;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BaytReel.Core.Tests;

[Collection(ApiCollection.Name)]
public sealed class SyncTests : IAsyncLifetime
{
    private const string Site = "https://agency.example";

    private readonly BaytReelApiFactory _factory;
    private readonly FakeWebsite _web = new();

    public SyncTests(ApiFixture fixture)
    {
        _factory = fixture.CreateFactory(services =>
        {
            services.RemoveAll<ISafeFetcher>();
            services.AddSingleton<ISafeFetcher>(_web);
            services.RemoveAll<IPageRenderer>();
            services.AddSingleton<IPageRenderer>(_web);
        });
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    private static Dictionary<string, JsonElement> Config(int delayMs = 0) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(JsonSerializer.Serialize(new
        {
            baseUrl = Site,
            allowedHosts = new[] { "agency.example", "cdn.example" },
            delayMs,
            indexUrls = new[] { "/listings?page={page}" },
            listingUrlPattern = @"/property/(?<id>\d+)$",
            fields = new Dictionary<string, object>
            {
                ["ref"] = new { selector = ".ref", pattern = @"#?\s*(\S+)" },
                ["dealType"] = new { selector = ".deal" },
                ["category"] = new { selector = ".category" },
                ["title"] = new { selector = "h1" },
                ["description"] = new { selector = ".description" },
                ["price"] = new { selector = ".price" },
                ["location"] = new { selector = ".location" },
                ["photos"] = new { selector = ".gallery img", attribute = "src" },
            },
            attributes = new Dictionary<string, object>
            {
                ["bedrooms"] = new { selector = ".beds" },
                ["size_sqm"] = new { selector = ".size", pattern = @"([\d,]+)" },
            },
            dealTypeMap = new Dictionary<string, string> { ["Rental"] = "rent", ["Sale"] = "sale" },
        }, JsonDefaults.Options), JsonDefaults.Options)!;

    private static string Detail(int id, bool withTitle = true, string price = "USD 250,000") => $"""
        <html><body>
          {(withTitle ? $"<h1>Apartment {id} for {(id % 2 == 0 ? "rent" : "sale")}</h1>" : "")}
          <span class="ref"># CD{id:000000}</span><span class="deal">{(id % 2 == 0 ? "Rental" : "Sale")}</span>
          <span class="category">Apartment</span><span class="price">{price}</span>
          <span class="location">Achrafieh, Beirut</span><span class="beds">3</span><span class="size">1,250 m²</span>
          <div class="description">Bright flat. Call the owner on 03 123 456.</div>
          <div class="gallery"><img src="https://cdn.example/{id}/1.jpg"><img src="/img/{id}/2.jpg"></div>
        </body></html>
        """;

    /// <summary>Serves listings 1..count on 2 index pages, plus robots.txt.</summary>
    private void Serve(IEnumerable<int> ids, Func<int, string>? detail = null)
    {
        _web.Clear();
        _web.Page($"{Site}/robots.txt", "User-agent: *\nDisallow: /account/\n");
        var list = ids.ToList();
        var pages = list.Chunk(Math.Max(1, (list.Count + 1) / 2)).ToList();
        for (var i = 0; i < pages.Count; i++)
        {
            var links = string.Join("", pages[i].Select(id => $"<a href=\"/property/{id}\">{id}</a>"));
            _web.Page($"{Site}/listings?page={i + 1}", $"<html><body>{links}<a href=\"/about\">About</a></body></html>");
        }

        _web.Page($"{Site}/listings?page={pages.Count + 1}", "<html><body>No more</body></html>");
        foreach (var id in list)
        {
            _web.Page($"{Site}/property/{id}", (detail ?? (x => Detail(x)))(id));
        }
    }

    private async Task<(TestAgency Agency, ListingSource Source)> SetUpAsync(string? permission = "Signed letter, 2026-11-20")
    {
        var agency = await _factory.CreateAgencyAsync();
        await using var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agency.Id);
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        var source = new ListingSource
        {
            Id = Guid.NewGuid(),
            Kind = ListingSourceKind.Website,
            Name = "Website",
            Config = Config(),
            PermissionNote = permission,
            CreatedAt = _factory.Time.GetUtcNow(),
        };
        db.ListingSources.Add(source);
        await db.SaveChangesAsync();
        return (agency, source);
    }

    private async Task<SyncRun> SyncAsync(TestAgency agency, ListingSource source)
    {
        _factory.Time.Advance(TimeSpan.FromDays(1));
        await using var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agency.Id);
        return await scope.ServiceProvider.GetRequiredService<SyncRunner>().RunAsync(source, null, default);
    }

    private async Task<T> QueryAsync<T>(Guid agencyId, Func<CoreDbContext, Task<T>> query)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agencyId);
        return await query(scope.ServiceProvider.GetRequiredService<CoreDbContext>());
    }

    [Fact]
    public async Task FirstSync_ReadsEveryListing_AndMapsTheFields()
    {
        var (agency, source) = await SetUpAsync();
        Serve(Enumerable.Range(1, 4));

        var run = await SyncAsync(agency, source);

        Assert.Equal(SyncRunStatus.Complete, run.Status);
        Assert.Equal((4, 4, 0), (run.Found, run.Created, run.FailedPages));
        Assert.All(run.MissingFields.Values, v => Assert.Equal(0, v));
        var listing = await QueryAsync(agency.Id, db => db.Listings.Include(l => l.Photos).SingleAsync(l => l.Ref == "CD000002"));
        Assert.Equal(("rent", 250_000L, "USD", PricePeriod.Monthly), (listing.DealType, listing.PriceAmount!.Value, listing.PriceCurrency, listing.PricePeriod));
        Assert.Equal(3, listing.Attributes["bedrooms"].GetInt64());
        Assert.Equal(1250, listing.Attributes["size_sqm"].GetInt64());
        Assert.Equal(["https://cdn.example/2/1.jpg", "https://agency.example/img/2/2.jpg"], listing.Photos.OrderBy(p => p.Position).Select(p => p.SourceUrl));
        Assert.DoesNotContain(_web.Requested, u => u.EndsWith("/about"));
        var check = await QueryAsync(agency.Id, db => db.Jobs.SingleAsync(j => j.Type == CheckRunner.JobType));
        Assert.Equal($"check_listings:{run.Id:N}", check.IdempotencyKey);
    }

    [Fact]
    public async Task ListingMissingFromCompleteRuns_IsPossiblyRemovedThenRemoved_AndComesBackWhenSeen()
    {
        var (agency, source) = await SetUpAsync();
        var all = Enumerable.Range(1, 60).ToList();
        Serve(all);
        await SyncAsync(agency, source);

        Serve(all.Where(i => i != 7));
        var second = await SyncAsync(agency, source);
        var third = await SyncAsync(agency, source);
        Assert.Equal((SyncRunStatus.Complete, 0), (second.Status, second.MarkedPossiblyRemoved));
        Assert.Equal((SyncRunStatus.Complete, 1), (third.Status, third.MarkedPossiblyRemoved));
        Assert.Equal(ListingStatus.PossiblyRemoved, await QueryAsync(agency.Id, db => db.Listings.Where(l => l.Ref == "CD000007").Select(l => l.Status).SingleAsync()));

        var fourth = await SyncAsync(agency, source);
        Assert.Equal(1, fourth.MarkedRemoved);

        Serve(all);
        await SyncAsync(agency, source);
        Assert.Equal(ListingStatus.Active, await QueryAsync(agency.Id, db => db.Listings.Where(l => l.Ref == "CD000007").Select(l => l.Status).SingleAsync()));
    }

    [Fact]
    public async Task FailedRun_NeverRemovesListings()
    {
        var (agency, source) = await SetUpAsync();
        Serve(Enumerable.Range(1, 10));
        await SyncAsync(agency, source);

        _web.Page($"{Site}/listings?page=1", "", HttpStatusCode.ServiceUnavailable);
        for (var i = 0; i < 3; i++)
        {
            var run = await SyncAsync(agency, source);
            Assert.Equal(SyncRunStatus.Incomplete, run.Status);
            Assert.Contains("fatal:index_unavailable", run.IncompleteReasons);
        }

        Assert.Equal(10, await QueryAsync(agency.Id, db => db.Listings.CountAsync(l => l.Status == ListingStatus.Active)));
    }

    [Fact]
    public async Task TooManyFailedPages_OrAShrunkSite_MakeTheRunIncomplete()
    {
        var (agency, source) = await SetUpAsync();
        var all = Enumerable.Range(1, 200).ToList();
        Serve(all);
        await SyncAsync(agency, source);

        // 5 of 200 detail pages fail (2.5%).
        foreach (var id in all.Take(5))
        {
            _web.Page($"{Site}/property/{id}", "", HttpStatusCode.InternalServerError);
        }

        var failing = await SyncAsync(agency, source);
        Assert.Equal(["failed_pages"], failing.IncompleteReasons);

        // Only 120 of 200 listings found: outside ±10% / ±50.
        Serve(all.Take(120));
        var shrunk = await SyncAsync(agency, source);
        Assert.Equal(["count_out_of_band"], shrunk.IncompleteReasons);
        Assert.Equal(0, shrunk.MarkedPossiblyRemoved);
        Assert.Equal(200, await QueryAsync(agency.Id, db => db.Listings.CountAsync(l => l.Status == ListingStatus.Active)));
    }

    [Fact]
    public async Task TitlesDisappearing_FlagALayoutChange()
    {
        var (agency, source) = await SetUpAsync();
        Serve(Enumerable.Range(1, 20));
        await SyncAsync(agency, source);

        Serve(Enumerable.Range(1, 20), id => Detail(id, withTitle: false));
        var run = await SyncAsync(agency, source);

        Assert.True(run.LayoutChanged);
        Assert.Equal(SyncRunStatus.Incomplete, run.Status);
        Assert.Equal(20, run.MissingFields["title"]);
    }

    [Fact]
    public async Task WebsiteWithoutPermissionOnFile_IsNotRead()
    {
        var (agency, source) = await SetUpAsync(permission: null);
        Serve(Enumerable.Range(1, 3));

        var run = await SyncAsync(agency, source);

        Assert.Equal(["fatal:no_permission_on_file"], run.IncompleteReasons);
        Assert.Empty(_web.Requested);
    }

    [Fact]
    public async Task PagesRobotsDisallows_AreNotFetched()
    {
        var (agency, source) = await SetUpAsync();
        Serve(Enumerable.Range(1, 3));
        _web.Page($"{Site}/robots.txt", "User-agent: *\nDisallow: /property/2\n");

        var run = await SyncAsync(agency, source);

        Assert.Equal(1, run.FailedPages);
        Assert.DoesNotContain(_web.Requested, u => u.EndsWith("/property/2"));
    }

    [Fact]
    public async Task Admin_CreatesASourceWithANightlySchedule_StaffSeeHealth_AndCanSyncNow()
    {
        var agency = await _factory.CreateAgencyAsync();
        var other = await _factory.CreateAgencyAsync();
        var admin = await _factory.AdminClientAsync();

        var bad = await admin.PostAsJsonAsync($"/api/admin/agencies/{agency.Id}/sources",
            new { name = "Website", config = new { baseUrl = "ftp://x", allowedHosts = Array.Empty<string>(), listingUrlPattern = "(" } }, JsonDefaults.Options);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        var created = await admin.PostAsJsonAsync($"/api/admin/agencies/{agency.Id}/sources",
            new { name = "Website", kind = "website", config = Config(delayMs: 1500), permissionNote = "Signed letter", nightlyHourUtc = 0 }, JsonDefaults.Options);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var source = (await created.Content.ReadFromJsonAsync<SourceHealthResponse>(JsonDefaults.Options))!;

        var health = await agency.Owner.GetFromJsonAsync<List<SourceHealthResponse>>("/api/sources", JsonDefaults.Options);
        var only = Assert.Single(health!);
        Assert.Equal((source.Id, false, true), (only.Id, only.Healthy, only.PermissionOnFile));
        var schedule = await QueryAsync(agency.Id, db => db.Schedules.SingleAsync(s => s.AgencyId == agency.Id));
        Assert.Equal((SyncRunner.JobType, TimeSpan.FromDays(1)), (schedule.JobType, schedule.Interval));

        Assert.Equal(HttpStatusCode.Accepted, (await agency.Owner.PostAsync($"/api/sources/{source.Id}/sync", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await agency.Owner.PostAsync($"/api/sources/{source.Id}/sync", null)).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await other.Owner.PostAsync($"/api/sources/{source.Id}/sync", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Owner.GetAsync($"/api/sources/{source.Id}/runs")).StatusCode);
        Assert.Empty((await other.Owner.GetFromJsonAsync<List<SourceHealthResponse>>("/api/sources", JsonDefaults.Options))!);
        // Every user of the agency may sync (one role); a teammate sees the sync already queued.
        var teammate = await _factory.AddMemberAsync(agency);
        Assert.Equal(HttpStatusCode.Conflict, (await teammate.PostAsync($"/api/sources/{source.Id}/sync", null)).StatusCode);
    }

    [Fact]
    public async Task Admin_AddsAWebsiteByItsAddressOnly_TheFirstSyncWorksOutItsReaderWithTheAi()
    {
        var agency = await _factory.CreateAgencyAsync(Products.Product.Fix);
        var admin = await _factory.AdminClientAsync();
        var url = $"/api/admin/agencies/{agency.Id}/sources";

        await (await admin.PostAsJsonAsync(url, new { kind = "website" }, JsonDefaults.Options))
            .AssertValidationErrorAsync("websiteUrl", ValidationCodes.Required);
        await (await admin.PostAsJsonAsync(url, new { kind = "website", websiteUrl = "not a site" }, JsonDefaults.Options))
            .AssertValidationErrorAsync("websiteUrl", ValidationCodes.InvalidUrl);

        var created = await admin.PostAsJsonAsync(url, new { kind = "website", websiteUrl = "agency.example/listings" }, JsonDefaults.Options);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var source = (await created.Content.ReadFromJsonAsync<SourceHealthResponse>(JsonDefaults.Options))!;
        Assert.Equal(("agency.example", true), (source.Name, source.PermissionOnFile));
        var stored = await QueryAsync(agency.Id, db => db.ListingSources.SingleAsync(s => s.Id == source.Id));
        Assert.Equal("https://agency.example", stored.Config["baseUrl"].GetString());
        Assert.Equal(["agency.example", "www.agency.example"], stored.Config["allowedHosts"].EnumerateArray().Select(h => h.GetString()));
        Assert.Equal(SourceErrorCodes.PermissionConfirmedOnCreate, stored.PermissionNote);
        // Read only when an admin presses Sync now: no nightly schedule unless one is asked for.
        Assert.False(await QueryAsync(agency.Id, db => db.Schedules.AnyAsync(s => s.AgencyId == agency.Id)));

        await NoDelayAsync(agency.Id, source.Id);
        Serve(Enumerable.Range(1, 8));
        _web.Page($"{Site}/", """<html><body><a href="/listings?page=1">All</a><a href="/property/1">One</a><a href="/about">About</a></body></html>""");
        _factory.Ai.Answer("""{"listingUrlPattern":"/property/(?<id>\\d+)$","useSitemap":false,"indexUrl":"/listings?page={page}"}""");
        _factory.Ai.Answer("""
            {"fields":[
              {"name":"title","selector":"h1","attribute":null,"pattern":null},
              {"name":"ref","selector":".ref","attribute":null,"pattern":"#?\\s*(\\S+)"},
              {"name":"price","selector":".price","attribute":null,"pattern":null},
              {"name":"dealType","selector":".deal","attribute":null,"pattern":null},
              {"name":"location","selector":".nowhere","attribute":null,"pattern":null},
              {"name":"phone","selector":".description","attribute":null,"pattern":null},
              {"name":"photos","selector":".gallery img","attribute":"src","pattern":null}],
             "attributes":[
              {"name":"bedrooms","selector":".beds","attribute":null,"pattern":null},
              {"name":"pool_size","selector":".size","attribute":null,"pattern":null}],
             "dealTypeMap":[{"siteWord":"Rental","dealType":"rent"},{"siteWord":"Sale","dealType":"sale"}]}
            """);

        var run = await SyncJobAsync(agency.Id, source.Id);

        Assert.Equal((SyncRunStatus.Complete, 8), (run.Status, run.Found));
        var config = (await QueryAsync(agency.Id, db => db.ListingSources.SingleAsync(s => s.Id == source.Id))).Config;
        Assert.Equal("/property/(?<id>\\d+)$", config["listingUrlPattern"].GetString());
        Assert.Equal(["/listings?page={page}"], config["indexUrls"].EnumerateArray().Select(u => u.GetString()));
        // Only names BaytReel knows, and only selectors that read something on the sample pages.
        Assert.Equal(["dealType", "photos", "price", "ref", "title"], config["fields"].EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(["bedrooms"], config["attributes"].EnumerateObject().Select(p => p.Name));
        var listing = await QueryAsync(agency.Id, db => db.Listings.SingleAsync(l => l.Ref == "CD000002"));
        Assert.Equal(("rent", "Apartment 2 for rent"), (listing.DealType, listing.Title));

        // The pages went to the AI as delimited data, without the phone number in the description.
        var fieldsRequest = _factory.Ai.Requests.Last();
        Assert.Contains("Bright flat", fieldsRequest.User);
        Assert.DoesNotContain("03 123 456", fieldsRequest.User);
        Assert.Contains("[phone]", fieldsRequest.User);

        // A map the AI made that later reads nothing is worked out again on the next sync.
        _web.Clear();
        _web.Page($"{Site}/robots.txt", "User-agent: *\n");
        _web.Page($"{Site}/listings?page=1", "<html><body>Moved</body></html>");
        var empty = await SyncJobAsync(agency.Id, source.Id);
        Assert.Equal(0, empty.Found);
        var forgotten = (await QueryAsync(agency.Id, db => db.ListingSources.SingleAsync(s => s.Id == source.Id))).Config;
        Assert.Equal(["allowedHosts", "baseUrl", "delayMs"], forgotten.Keys.Order());
    }

    [Fact]
    public async Task ASiteThatShowsListingsOnlyWithJavaScript_IsReadInTheBrowser_WithoutAFile()
    {
        var agency = await _factory.CreateAgencyAsync(Products.Product.Fix);
        var admin = await _factory.AdminClientAsync();
        var source = (await (await admin.PostAsJsonAsync($"/api/admin/agencies/{agency.Id}/sources", new { kind = "website", websiteUrl = "agency.example" }, JsonDefaults.Options))
            .Content.ReadFromJsonAsync<SourceHealthResponse>(JsonDefaults.Options))!;
        await NoDelayAsync(agency.Id, source.Id);

        // Read plainly, every page is the same empty app shell; the listings appear once scripts run.
        _web.Clear();
        _web.CanRender = true;
        const string shell = """<html><body><div id="root"></div><script src="/static/main.js"></script></body></html>""";
        _web.Page($"{Site}/robots.txt", "User-agent: *\nDisallow: /account/\n");
        _web.Page($"{Site}/", shell);
        _web.Rendered($"{Site}/", """<html><body><a href="/all-properties">All</a><a href="/property/1">1</a><a href="/property/2">2</a></body></html>""");
        _web.Rendered($"{Site}/all-properties?page=1", $"<html><body>{string.Join("", Enumerable.Range(1, 3).Select(i => $"<a href=\"/property/{i}\">{i}</a>"))}</body></html>");
        _web.Rendered($"{Site}/all-properties?page=2", """<html><body><a href="/property/4">4</a></body></html>""");
        _web.Rendered($"{Site}/all-properties?page=3", "<html><body>No more</body></html>");
        foreach (var id in Enumerable.Range(1, 4))
        {
            _web.Page($"{Site}/property/{id}", shell);
            _web.Rendered($"{Site}/property/{id}", Detail(id));
        }

        var asked = _factory.Ai.Requests.Count;
        _factory.Ai.Answer("""{"listingUrlPattern":"/property/(?<id>\\d+)$","useSitemap":false,"indexUrl":"/all-properties?page={page}"}""");
        _factory.Ai.Answer("""
            {"fields":[
              {"name":"title","selector":"h1","attribute":null,"pattern":null},
              {"name":"ref","selector":".ref","attribute":null,"pattern":"#?\\s*(\\S+)"},
              {"name":"price","selector":".price","attribute":null,"pattern":null}],
             "attributes":[],"dealTypeMap":[]}
            """);

        var run = await SyncJobAsync(agency.Id, source.Id);

        Assert.Equal((SyncRunStatus.Complete, 4), (run.Status, run.Found));
        var config = (await QueryAsync(agency.Id, db => db.ListingSources.SingleAsync(s => s.Id == source.Id))).Config;
        Assert.True(config["render"].GetBoolean());
        // The plain read found no links, so the AI was asked only about the rendered pages.
        Assert.Equal(asked + 2, _factory.Ai.Requests.Count);
        Assert.Contains($"{Site}/property/2", _factory.Ai.Requests.ElementAt(asked).User);
        var listing = await QueryAsync(agency.Id, db => db.Listings.SingleAsync(l => l.Ref == "CD000004"));
        Assert.Equal(("Apartment 4 for rent", 250_000L), (listing.Title, listing.PriceAmount));
        // Listing pages were opened in the browser; robots.txt was still read plainly.
        Assert.Contains($"render:{Site}/property/4", _web.Requested);
        Assert.DoesNotContain($"{Site}/property/4", _web.Requested);
        Assert.Contains($"{Site}/robots.txt", _web.Requested);
    }

    /// <summary>
    /// Shaped like a real portal: its sitemap index leads to a plain sitemap of static pages that also lists a
    /// "dynamic-sitemap", itself an index of many small listing sitemaps; no page links to listings plainly.
    /// </summary>
    [Fact]
    public async Task ListingsOnlyInASitemapNestedInsideAPlainSitemap_AreFound()
    {
        var agency = await _factory.CreateAgencyAsync(Products.Product.Fix);
        var admin = await _factory.AdminClientAsync();
        var source = (await (await admin.PostAsJsonAsync($"/api/admin/agencies/{agency.Id}/sources", new { kind = "website", websiteUrl = "agency.example" }, JsonDefaults.Options))
            .Content.ReadFromJsonAsync<SourceHealthResponse>(JsonDefaults.Options))!;
        await NoDelayAsync(agency.Id, source.Id);

        static string UrlSet(IEnumerable<string> urls) =>
            $"""<?xml version="1.0"?><urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">{string.Join("", urls.Select(u => $"<url><loc>{u}</loc></url>"))}</urlset>""";
        static string Index(IEnumerable<string> urls) =>
            $"""<?xml version="1.0"?><sitemapindex xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">{string.Join("", urls.Select(u => $"<sitemap><loc>{u}</loc></sitemap>"))}</sitemapindex>""";

        _web.Clear();
        _web.Page($"{Site}/robots.txt", "User-agent: *\n");
        _web.Page($"{Site}/", """<html><body><a href="/about">About</a><a href="/buy">Buy</a></body></html>""");
        _web.Page($"{Site}/sitemap.xml", Index([$"{Site}/sitemap-0.xml"]));
        _web.Page($"{Site}/sitemap-0.xml", UrlSet([$"{Site}/about", $"{Site}/buy", $"{Site}/rent", $"{Site}/dynamic-sitemap"]));
        // 30 listing sitemaps of 2 listings each: the detector samples a few of them, the sync reads them all.
        _web.Page($"{Site}/dynamic-sitemap", Index(Enumerable.Range(0, 30).Select(i => $"{Site}/dynamic-sitemap-{i}.xml")));
        for (var i = 0; i < 30; i++)
        {
            _web.Page($"{Site}/dynamic-sitemap-{i}.xml", UrlSet([$"{Site}/property/{2 * i + 1}", $"{Site}/property/{2 * i + 2}"]));
        }

        foreach (var id in Enumerable.Range(1, 60))
        {
            _web.Page($"{Site}/property/{id}", Detail(id));
        }

        var asked = _factory.Ai.Requests.Count;
        _factory.Ai.Answer("""{"listingUrlPattern":"/property/(?<id>\\d+)$","useSitemap":true,"indexUrl":null}""");
        _factory.Ai.Answer("""
            {"fields":[
              {"name":"title","selector":"h1","attribute":null,"pattern":null},
              {"name":"ref","selector":".ref","attribute":null,"pattern":"#?\\s*(\\S+)"}],
             "attributes":[],"dealTypeMap":[]}
            """);

        var run = await SyncJobAsync(agency.Id, source.Id);

        Assert.Equal((SyncRunStatus.Complete, 60), (run.Status, run.Found));
        var config = (await QueryAsync(agency.Id, db => db.ListingSources.SingleAsync(s => s.Id == source.Id))).Config;
        Assert.Equal($"{Site}/sitemap.xml", config["sitemapUrl"].GetString());
        // The AI saw listings from across the nested sitemaps (first and last sections), and not the sitemaps themselves.
        var pagesRequest = _factory.Ai.Requests.ElementAt(asked).User;
        Assert.Contains($"{Site}/property/1\n", pagesRequest);
        Assert.Contains($"{Site}/property/60", pagesRequest);
        Assert.DoesNotContain("dynamic-sitemap", pagesRequest);
    }

    [Fact]
    public async Task ASiteWithoutListingPages_FailsTheSyncWithAReason_AndKeepsOnlyTheAddress()
    {
        var agency = await _factory.CreateAgencyAsync(Products.Product.Fix);
        var admin = await _factory.AdminClientAsync();
        var source = (await (await admin.PostAsJsonAsync($"/api/admin/agencies/{agency.Id}/sources", new { kind = "website", websiteUrl = "https://agency.example" }, JsonDefaults.Options))
            .Content.ReadFromJsonAsync<SourceHealthResponse>(JsonDefaults.Options))!;
        _web.Clear();
        _web.Page($"{Site}/robots.txt", "User-agent: *\n");
        _web.Page($"{Site}/", """<html><body><a href="/about">About</a><a href="/contact">Contact</a></body></html>""");
        _factory.Ai.Answer("""{"listingUrlPattern":"/property/(?<id>\\d+)","useSitemap":false,"indexUrl":null}""");

        var run = await SyncJobAsync(agency.Id, source.Id);

        Assert.Equal(["fatal:reader_no_listing_pages"], run.IncompleteReasons);
        var config = (await QueryAsync(agency.Id, db => db.ListingSources.SingleAsync(s => s.Id == source.Id))).Config;
        Assert.False(WebsiteSourceConfig.IsReaderSetUp(config));
    }

    /// <summary>
    /// Saved rendered pages of a real agency website (a single-page app: no sitemap, an empty shell
    /// when read plainly, a paged "all properties" list, listing pages with their fields in styled
    /// blocks). The AI's answers are scripted (an index address without a page number, as the real
    /// model gave on staging), but links, paging, matching and field reading run against the real
    /// site's markup. Its list moves through pages with buttons, not links, so the reader finds the
    /// "?page=" form itself.
    /// </summary>
    [Fact]
    public async Task ARealSinglePageAppSite_IsWorkedOut_AndItsListingsRead()
    {
        const string site = "https://confidencerealestate.com";
        var agency = await _factory.CreateAgencyAsync(Products.Product.Fix);
        var admin = await _factory.AdminClientAsync();
        var source = (await (await admin.PostAsJsonAsync($"/api/admin/agencies/{agency.Id}/sources", new { kind = "website", websiteUrl = "confidencerealestate.com", testLimit = 11 }, JsonDefaults.Options))
            .Content.ReadFromJsonAsync<SourceHealthResponse>(JsonDefaults.Options))!;
        await NoDelayAsync(agency.Id, source.Id);

        _web.Clear();
        _web.CanRender = true;
        _web.Page($"{site}/robots.txt", "User-agent: *\nDisallow: /login\nDisallow: /add-property\nAllow: /home\n");
        // Plainly, every path answers the same app shell, the sitemap address too.
        const string shell = """<!doctype html><html><head><title>Real Estate</title></head><body><div id="root"></div><script src="/static/js/main.js"></script></body></html>""";
        foreach (var path in new[] { "/", "/sitemap.xml", "/all-properties" })
        {
            _web.Page(site + path, shell);
        }

        _web.Rendered($"{site}/", RealPage("home"));
        _web.Rendered($"{site}/all-properties", RealPage("all-properties-page-1"));
        _web.Rendered($"{site}/all-properties?page=2", RealPage("all-properties-page-2"));
        // Four listing pages are saved (only 51608's shows a floor; 51743 is a commercial unit with no bedrooms icon);
        // the other listings show the same markup.
        string[] ids = ["52265", "52102", "52101", "52071", "52049", "52035", "52033", "51935", "51931", "51852", "51762", "51753"];
        foreach (var id in ids)
        {
            _web.Rendered($"{site}/property/{id}", RealPage(id switch { "52102" => "property-52102", "51852" => "property-51608", "51935" => "property-51743", _ => "property-52265" }));
        }

        var asked = _factory.Ai.Requests.Count;
        _factory.Ai.Answer("""{"listingUrlPattern":"^https://(www\\.)?confidencerealestate\\.com/property/(?<id>\\d+)$","useSitemap":false,"indexUrl":"/all-properties"}""");
        _factory.Ai.Answer("""
            {"fields":[
              {"name":"title","selector":".detailed-info .info-title","attribute":null,"pattern":null},
              {"name":"ref","selector":".detailed-info .ltr-force","attribute":null,"pattern":null},
              {"name":"price","selector":".basic-info .price","attribute":null,"pattern":null},
              {"name":"location","selector":".basic-info #location-feature","attribute":null,"pattern":null},
              {"name":"category","selector":".detailed-info .first-specification .text-600","attribute":null,"pattern":null},
              {"name":"description","selector":".m-0.details-section .col-md-12 > div","attribute":null,"pattern":null},
              {"name":"photos","selector":".slider .swiper-slide img","attribute":"src","pattern":null}],
             "attributes":[
              {"name":"bedrooms","selector":".basic-info .feature","attribute":null,"pattern":"(\\d+)","label":"bedrooms icon"},
              {"name":"bathrooms","selector":".basic-info .feature","attribute":null,"pattern":"(\\d+)","label":"bathroom icon"},
              {"name":"size_sqm","selector":".basic-info .feature","attribute":null,"pattern":"(\\d+)","label":"area icon"},
              {"name":"parking_spaces","selector":".single-specification","attribute":null,"pattern":null,"label":"Parking Spaces"},
              {"name":"furnished","selector":".single-specification","attribute":null,"pattern":null,"label":"Furnished"},
              {"name":"floor","selector":".single-specification","attribute":null,"pattern":null,"label":"Floor"},
              {"name":"year_built","selector":".single-specification","attribute":null,"pattern":null,"label":"Year Built"}],
             "searchAttributes":["bedrooms","bathrooms","size_sqm","floor","furnished","condition","not_an_attribute"],
             "dealTypeMap":[]}
            """);

        var run = await SyncJobAsync(agency.Id, source.Id);

        // 9 listings on the first page, the rest from page 2.
        Assert.Equal((SyncRunStatus.Incomplete, 11, 0), (run.Status, run.Found, run.FailedPages));
        Assert.Equal(["test_limit:11"], run.IncompleteReasons);
        Assert.Contains($"render:{site}/all-properties?page=2", _web.Requested);
        // The AI saw the listing links of the rendered home page, and the listing pages without contact details.
        Assert.Contains($"{site}/property/52265", _factory.Ai.Requests.ElementAt(asked).User);
        Assert.DoesNotContain("wa.me", _factory.Ai.Requests.ElementAt(asked + 1).User);
        var listing = await QueryAsync(agency.Id, db => db.Listings.Include(l => l.Photos).FirstAsync(l => l.Ref == "CD143282"));
        Assert.Equal(("Apartment", 260_000L, "Batroun Town, Batroun"), (listing.Category, listing.PriceAmount, listing.Location));
        Assert.StartsWith("Flexible Payment Plan", listing.Title);
        Assert.Equal(6, listing.Photos.Count);
        Assert.Equal((3, 175), (listing.Attributes["bedrooms"].GetInt32(), listing.Attributes["size_sqm"].GetInt32()));
        Assert.Equal(11, await QueryAsync(agency.Id, db => db.Listings.CountAsync()));

        // The list page's search filters went to the AI; the map keeps the filters it names that are attributes.
        var fieldsRequest = _factory.Ai.Requests.ElementAt(asked + 1).User;
        Assert.Contains("search_form", fieldsRequest);
        Assert.Contains("Payment Type", fieldsRequest);
        var config = await QueryAsync(agency.Id, db => db.ListingSources.Where(s => s.Id == source.Id).Select(s => s.Config).SingleAsync());
        Assert.Equal(["bathrooms", "bedrooms", "condition", "floor", "furnished", "size_sqm"], config["searchFields"].EnumerateArray().Select(e => e.GetString()));
        // Label rows are read by their label wherever they sit. Floor is on none of the sample pages but is a
        // searchable label row like Parking Spaces, so it's kept; Year Built (not searchable, never read) isn't.
        var attributes = config["attributes"];
        Assert.Equal("Floor", attributes.GetProperty("floor").GetProperty("label").GetString());
        Assert.False(attributes.TryGetProperty("year_built", out _));
        var withParking = await QueryAsync(agency.Id, db => db.Listings.FirstAsync(l => l.Ref == "CD143145"));
        Assert.Equal(2, withParking.Attributes["parking_spaces"].GetInt32());
        Assert.False(withParking.Attributes.ContainsKey("floor"));
        Assert.False(listing.Attributes.ContainsKey("parking_spaces"));
        // Icons are read by their alt text: the commercial unit's only number besides its area is its bathrooms.
        var shop = await QueryAsync(agency.Id, db => db.Listings.FirstAsync(l => l.Ref == "BS142826"));
        Assert.Equal((1, 175), (shop.Attributes["bathrooms"].GetInt32(), shop.Attributes["size_sqm"].GetInt32()));
        Assert.False(shop.Attributes.ContainsKey("bedrooms"));
        var withFloor = await QueryAsync(agency.Id, db => db.Listings.FirstAsync(l => l.Ref == "JC142705"));
        Assert.Equal((1, 2), (withFloor.Attributes["floor"].GetInt32(), withFloor.Attributes["parking_spaces"].GetInt32()));
    }

    private static string RealPage(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "RealSites", "confidencerealestate.com", name + ".html"));

    [Fact]
    public async Task AHomePageTheBrowserCanNotOpen_SaysSo_InsteadOfNoLinks()
    {
        var agency = await _factory.CreateAgencyAsync(Products.Product.Fix);
        var admin = await _factory.AdminClientAsync();
        var source = (await (await admin.PostAsJsonAsync($"/api/admin/agencies/{agency.Id}/sources", new { kind = "website", websiteUrl = "https://agency.example" }, JsonDefaults.Options))
            .Content.ReadFromJsonAsync<SourceHealthResponse>(JsonDefaults.Options))!;
        _web.Clear();
        _web.CanRender = true;
        _web.Page($"{Site}/robots.txt", "User-agent: *\n");
        _web.Page($"{Site}/", """<html><body><div id="root"></div></body></html>""");
        _web.RenderFails($"{Site}/", "timeout");

        var run = await SyncJobAsync(agency.Id, source.Id);

        Assert.Equal(["fatal:reader_render_timeout"], run.IncompleteReasons);
        Assert.Contains($"render:{Site}/", _web.Requested);
    }

    [Fact]
    public async Task AHomePageThatAnswersAnError_IsReportedAsUnreadable()
    {
        var agency = await _factory.CreateAgencyAsync(Products.Product.Fix);
        var admin = await _factory.AdminClientAsync();
        var source = (await (await admin.PostAsJsonAsync($"/api/admin/agencies/{agency.Id}/sources", new { kind = "website", websiteUrl = "https://agency.example" }, JsonDefaults.Options))
            .Content.ReadFromJsonAsync<SourceHealthResponse>(JsonDefaults.Options))!;
        _web.Clear();
        _web.CanRender = false;
        _web.Page($"{Site}/robots.txt", "User-agent: *\n");
        _web.Page($"{Site}/", "Forbidden", System.Net.HttpStatusCode.Forbidden);

        var run = await SyncJobAsync(agency.Id, source.Id);

        Assert.Equal(["fatal:reader_home_unreadable"], run.IncompleteReasons);
    }

    /// <summary>The reader's polite delay waits on the test clock; these tests read without it.</summary>
    private Task NoDelayAsync(Guid agencyId, Guid sourceId) => QueryAsync(agencyId, async db =>
    {
        var source = await db.ListingSources.SingleAsync(s => s.Id == sourceId);
        source.Config = new Dictionary<string, JsonElement>(source.Config) { ["delayMs"] = JsonSerializer.SerializeToElement(0) };
        return await db.SaveChangesAsync();
    });

    private async Task<SyncRun> SyncJobAsync(Guid agencyId, Guid sourceId)
    {
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agencyId);
            await scope.ServiceProvider.GetRequiredService<SyncRunner>()
                .HandleAsync(new SyncSource(sourceId), new JobContext(Guid.NewGuid(), SyncRunner.JobType, agencyId, 1, 3), default);
        }

        return await QueryAsync(agencyId, db => db.SyncRuns.Where(r => r.SourceId == sourceId).OrderByDescending(r => r.StartedAt).ThenByDescending(r => r.Id).FirstAsync());
    }

    [Fact]
    public async Task ASyncCutOffByARestart_GoesOnWhereItStopped_WhenItsJobRunsAgain()
    {
        var (agency, source) = await SetUpAsync();
        Serve(Enumerable.Range(1, 10));
        var jobId = Guid.NewGuid();

        async Task AttemptAsync(CancellationToken cancellationToken)
        {
            await using var scope = _factory.Services.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agency.Id);
            await scope.ServiceProvider.GetRequiredService<SyncRunner>()
                .HandleAsync(new SyncSource(source.Id), new JobContext(jobId, SyncRunner.JobType, agency.Id, 1, 3), cancellationToken);
        }

        // The worker shuts down while it reads listing 6.
        using (var restart = new CancellationTokenSource())
        {
            _web.OnGet = url => { if (url.AbsolutePath == "/property/6") restart.Cancel(); };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => AttemptAsync(restart.Token));
        }

        var cutOff = await QueryAsync(agency.Id, db => db.SyncRuns.SingleAsync(r => r.SourceId == source.Id));
        Assert.Equal(SyncRunStatus.Running, cutOff.Status);

        // The job runs again: the same run goes on, without reading the index or the first five listings again.
        _web.OnGet = null;
        while (_web.Requested.TryDequeue(out _))
        {
        }

        await AttemptAsync(default);

        var run = await QueryAsync(agency.Id, db => db.SyncRuns.SingleAsync(r => r.SourceId == source.Id));
        Assert.Equal((cutOff.Id, SyncRunStatus.Complete, 10, 0), (run.Id, run.Status, run.Found, run.FailedPages));
        Assert.Equal(10, await QueryAsync(agency.Id, db => db.Listings.CountAsync()));
        var fetched = _web.Requested.Where(u => u.Contains("/property/", StringComparison.Ordinal)).Order().ToList();
        Assert.Equal(Enumerable.Range(6, 5).Select(i => $"{Site}/property/{i}").Order(), fetched);
        Assert.DoesNotContain(_web.Requested, u => u.Contains("/listings?page=", StringComparison.Ordinal));
    }

    /// <summary>Like a real site: the listing pages never say Sale or Rent, the tiles on the list pages do.</summary>
    private const string FieldsAnswer = """
            {"fields":[
              {"name":"title","selector":"h1","attribute":null,"pattern":null},
              {"name":"ref","selector":".ref","attribute":null,"pattern":"#?\\s*(\\S+)"},
              {"name":"dealType","selector":".deal","attribute":null,"pattern":null}],
             "attributes":[],
             "cardFields":[
              {"name":"dealType","selector":".info .type:nth-child(2)","attribute":null,"pattern":null},
              {"name":"title","selector":".info a","attribute":null,"pattern":null},
              {"name":"phone","selector":".info","attribute":null,"pattern":null}],
             "dealTypeMap":[{"siteWord":"Sale","dealType":"sale"},{"siteWord":"Rental","dealType":"rent"}]}
            """;

    [Fact]
    public async Task SaleOrRentShownOnlyOnTheListCards_IsReadFromTheCards()
    {
        var agency = await _factory.CreateAgencyAsync(Products.Product.Fix);
        var admin = await _factory.AdminClientAsync();
        var source = (await (await admin.PostAsJsonAsync($"/api/admin/agencies/{agency.Id}/sources", new { kind = "website", websiteUrl = "agency.example" }, JsonDefaults.Options))
            .Content.ReadFromJsonAsync<SourceHealthResponse>(JsonDefaults.Options))!;
        await NoDelayAsync(agency.Id, source.Id);

        static string Card(int id) => $"""
            <div class="col"><div class="tile"><a href="/property/{id}"><img src="/img/{id}.jpg"></a>
              <div class="info"><span class="type">Apartment</span><span class="type">{(id % 2 == 0 ? "Rental" : "Sale")}</span>
              <a href="/property/{id}">Apartment {id}</a></div></div></div>
            """;
        _web.Clear();
        _web.Page($"{Site}/robots.txt", "User-agent: *\n");
        _web.Page($"{Site}/", """<html><body><a href="/listings">All properties</a></body></html>""");
        _web.Page($"{Site}/listings?page=1", $"<html><body><div class=\"row\">{string.Join("", Enumerable.Range(1, 4).Select(Card))}</div></body></html>");
        _web.Page($"{Site}/listings?page=2", $"<html><body><div class=\"row\">{Card(5)}{Card(6)}</div></body></html>");
        _web.Page($"{Site}/listings?page=3", "<html><body>No more</body></html>");
        foreach (var id in Enumerable.Range(1, 6))
        {
            _web.Page($"{Site}/property/{id}", Detail(id).Replace($"<span class=\"deal\">{(id % 2 == 0 ? "Rental" : "Sale")}</span>", "", StringComparison.Ordinal));
        }

        var asked = _factory.Ai.Requests.Count;
        _factory.Ai.Answer("""{"listingUrlPattern":"/property/(?<id>\\d+)$","useSitemap":false,"indexUrl":"/listings?page={page}"}""");
        _factory.Ai.Answer(FieldsAnswer);

        var run = await SyncJobAsync(agency.Id, source.Id);

        Assert.Equal((SyncRunStatus.Complete, 6), (run.Status, run.Found));
        var config = (await QueryAsync(agency.Id, db => db.ListingSources.SingleAsync(s => s.Id == source.Id))).Config;
        // Only what the pages don't show, and only names BaytReel knows.
        Assert.Equal(["dealType"], config["cardFields"].EnumerateObject().Select(p => p.Name));
        Assert.False(config["fields"].TryGetProperty("dealType", out _));
        // The AI saw the sample cards next to the sample pages.
        Assert.Contains("listing_card_1", _factory.Ai.Requests.Last().User);
        var deals = await QueryAsync(agency.Id, db => db.Listings.OrderBy(l => l.Ref).Select(l => l.DealType).ToListAsync());
        Assert.Equal(["sale", "rent", "sale", "rent", "sale", "rent"], deals);
        Assert.Equal(ReaderMapDetector.MapVersion, config["readerMapVersion"].GetInt32());

        // A map the AI made before cards were read (no version, no card fields) is worked out again on the next sync.
        await QueryAsync(agency.Id, async db =>
        {
            var tracked = await db.ListingSources.SingleAsync(s => s.Id == source.Id);
            tracked.Config = tracked.Config.Where(kv => kv.Key is not ("readerMapVersion" or "cardFields")).ToDictionary(kv => kv.Key, kv => kv.Value);
            return await db.SaveChangesAsync();
        });
        _factory.Ai.Answer("""{"listingUrlPattern":"/property/(?<id>\\d+)$","useSitemap":false,"indexUrl":"/listings?page={page}"}""");
        _factory.Ai.Answer(FieldsAnswer);
        var again = await SyncJobAsync(agency.Id, source.Id);
        var redone = (await QueryAsync(agency.Id, db => db.ListingSources.SingleAsync(s => s.Id == source.Id))).Config;
        Assert.Equal((SyncRunStatus.Complete, ReaderMapDetector.MapVersion), (again.Status, redone["readerMapVersion"].GetInt32()));
        Assert.True(redone.ContainsKey("cardFields"));

        // If working it out again fails, the old map keeps reading the site.
        await QueryAsync(agency.Id, async db =>
        {
            var tracked = await db.ListingSources.SingleAsync(s => s.Id == source.Id);
            tracked.Config = tracked.Config.Where(kv => kv.Key != "readerMapVersion").ToDictionary(kv => kv.Key, kv => kv.Value);
            return await db.SaveChangesAsync();
        });
        _factory.Ai.Answer("not json");
        _factory.Ai.Answer("not json");
        var kept = await SyncJobAsync(agency.Id, source.Id);
        Assert.Equal((SyncRunStatus.Complete, 6), (kept.Status, kept.Found));
    }

    [Theory]
    [InlineData("#cd143282 ", "CD143282")]
    [InlineData("REF#CD143282", "CD143282")]
    [InlineData("Ref: CD-1", "CD-1")]
    [InlineData("Ref. No: A12", "A12")]
    [InlineData("Reference No. 512", "512")]
    [InlineData("Property ID: 9981", "9981")]
    [InlineData("المرجع: 77", "77")]
    [InlineData("CD 143144", "CD143144")]
    [InlineData("REF123", "REF123")]
    [InlineData("NO-17", "NO-17")]
    [InlineData(" # ", null)]
    public void Refs_AreNormalized(string text, string? expected) =>
        Assert.Equal(expected, ListingStore.NormalizeRef(text));

    [Theory]
    [InlineData("Rental", "rent")]
    [InlineData("For Rent", "rent")]
    [InlineData("Property for Sale", "sale")]
    [InlineData("Sale or Rent", "Sale or Rent")]
    [InlineData("Wholesale", "Wholesale")]
    public void DealTypeWording_IsMapped(string text, string expected) =>
        Assert.Equal(expected, WebsiteSource.MapDealType(text, new Dictionary<string, string> { ["Rental"] = "rent", ["Rent"] = "rent", ["Sale"] = "sale" }));

    [Fact]
    public async Task Admin_SeesEverySourceWithItsAgency_AndCanSyncNow_OthersGet404()
    {
        var (agency, source) = await SetUpAsync();
        Serve(Enumerable.Range(1, 3));
        await SyncAsync(agency, source);
        var admin = await _factory.AdminClientAsync();

        var sources = await admin.GetFromJsonAsync<List<AdminSourceResponse>>("/api/admin/sources", JsonDefaults.Options);
        var mine = Assert.Single(sources!, s => s.Source.Id == source.Id);
        Assert.Equal((agency.Id, true, 3), (mine.AgencyId, mine.Source.Healthy, mine.Source.ExpectedListings));
        var agencies = await admin.GetFromJsonAsync<List<AdminAgencyResponse>>("/api/admin/agencies", JsonDefaults.Options);
        Assert.Equal(3, agencies!.Single(a => a.Id == agency.Id).ActiveListings);

        Assert.False(mine.Source.Syncing);
        Assert.Equal(HttpStatusCode.Accepted, (await admin.PostAsync($"/api/admin/sources/{source.Id}/sync", null)).StatusCode);
        sources = await admin.GetFromJsonAsync<List<AdminSourceResponse>>("/api/admin/sources", JsonDefaults.Options);
        Assert.True(sources!.Single(s => s.Source.Id == source.Id).Source.Syncing);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync($"/api/admin/sources/{source.Id}/sync", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync($"/api/admin/sources/{Guid.NewGuid()}/sync", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await agency.Owner.GetAsync("/api/admin/sources")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await agency.Owner.PostAsync($"/api/admin/sources/{source.Id}/sync", null)).StatusCode);
    }

    [Fact]
    public async Task ATestSync_ReadsOnlyTheFirstListings_AndRemovesNothing()
    {
        var (agency, source) = await SetUpAsync();
        Serve(Enumerable.Range(1, 10));
        Assert.Equal(SyncRunStatus.Complete, (await SyncJobAsync(agency.Id, source.Id)).Status);

        var admin = await _factory.AdminClientAsync();
        var edited = await admin.PutAsJsonAsync($"/api/admin/sources/{source.Id}", new { name = source.Name, testLimit = 3 }, JsonDefaults.Options);
        Assert.Equal(3, (await edited.Content.ReadFromJsonAsync<SourceHealthResponse>(JsonDefaults.Options))!.TestLimit);

        _web.Requested.Clear();
        var limited = await SyncJobAsync(agency.Id, source.Id);

        Assert.Equal((SyncRunStatus.Incomplete, 3, 0), (limited.Status, limited.Found, limited.MarkedPossiblyRemoved));
        Assert.Equal("test_limit:3", limited.IncompleteReasons[0]);
        // Discovery stopped once it had enough links: the second index page was never read.
        Assert.DoesNotContain(_web.Requested, r => r.Contains("page=2"));
        Assert.Equal(10, await QueryAsync(agency.Id, db => db.Listings.CountAsync(l => l.Status == ListingStatus.Active)));
    }

    [Fact]
    public async Task ARunCutOffByARestart_IsClosedByTheNextSync_AndAnOldQueuedLimitIsKept()
    {
        var (agency, source) = await SetUpAsync();
        Serve(Enumerable.Range(1, 10));
        await QueryAsync(agency.Id, db =>
        {
            db.SyncRuns.Add(new SyncRun { AgencyId = agency.Id, Id = Guid.CreateVersion7(), SourceId = source.Id, StartedAt = _factory.Time.GetUtcNow().AddHours(-1) });
            return db.SaveChangesAsync();
        });

        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agency.Id);
            await scope.ServiceProvider.GetRequiredService<SyncRunner>()
                .HandleAsync(new SyncSource(source.Id, Limit: 2), new JobContext(Guid.NewGuid(), SyncRunner.JobType, agency.Id, 1, 3), default);
        }

        var runs = await QueryAsync(agency.Id, db => db.SyncRuns.Where(r => r.SourceId == source.Id).OrderBy(r => r.StartedAt).ToListAsync());
        Assert.Equal((SyncRunStatus.Incomplete, "interrupted"), (runs[0].Status, runs[0].IncompleteReasons.Single()));
        Assert.Equal((2, "test_limit:2"), (runs[1].Found, runs[1].IncompleteReasons[0]));
        Assert.Equal(2, (await QueryAsync(agency.Id, db => db.ListingSources.SingleAsync(s => s.Id == source.Id))).TestLimit);
    }

    [Fact]
    public async Task Admin_StopsASync_TheRunEndsAsStopped_OthersGet404()
    {
        var (agency, source) = await SetUpAsync();
        Serve(Enumerable.Range(1, 4));
        var admin = await _factory.AdminClientAsync();
        Assert.Equal(HttpStatusCode.Accepted, (await admin.PostAsync($"/api/admin/sources/{source.Id}/sync", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await agency.Owner.PostAsync($"/api/admin/sources/{source.Id}/stop", null)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/admin/sources/{source.Id}/stop", null)).StatusCode);

        var sources = await admin.GetFromJsonAsync<List<AdminSourceResponse>>("/api/admin/sources", JsonDefaults.Options);
        Assert.False(sources!.Single(s => s.Source.Id == source.Id).Source.Syncing);
        Guid jobId;
        await using (var scope = _factory.Services.CreateAsyncScope())
        await using (var platform = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create())
        {
            jobId = await platform.Database.SqlQuery<Guid>($"""SELECT id AS "Value" FROM core.jobs WHERE agency_id = {agency.Id} AND type = {SyncRunner.JobType}""").SingleAsync();
        }

        // A worker that had already started this job sees the stop and ends the run without reading on.
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agency.Id);
            await scope.ServiceProvider.GetRequiredService<SyncRunner>()
                .HandleAsync(new SyncSource(source.Id), new JobContext(jobId, SyncRunner.JobType, agency.Id, 1, 3), default);
        }

        var run = await QueryAsync(agency.Id, db => db.SyncRuns.SingleAsync(r => r.SourceId == source.Id));
        Assert.Equal((SyncRunStatus.Incomplete, 0, "stopped"), (run.Status, run.Found, run.IncompleteReasons[0]));
        Assert.True(await QueryAsync(agency.Id, db => db.AuditLog.AnyAsync(a => a.Action == "admin.source_sync_stopped")));
    }

    [Fact]
    public async Task ARenderedSite_WithoutABrowser_StopsWithTheReason_AndKeepsItsMap()
    {
        var (agency, source) = await SetUpAsync();
        Serve(Enumerable.Range(1, 4));
        await QueryAsync(agency.Id, async db =>
        {
            var tracked = await db.ListingSources.SingleAsync(s => s.Id == source.Id);
            tracked.Config = new Dictionary<string, JsonElement>(tracked.Config) { ["render"] = JsonSerializer.SerializeToElement(true) };
            return await db.SaveChangesAsync();
        });
        _web.CanRender = false;

        var run = await SyncJobAsync(agency.Id, source.Id);

        Assert.Equal(["fatal:render_unavailable"], run.IncompleteReasons);
        var config = (await QueryAsync(agency.Id, db => db.ListingSources.SingleAsync(s => s.Id == source.Id))).Config;
        Assert.True(config.ContainsKey("listingUrlPattern"));
    }

    [Fact]
    public async Task Admin_EditsASource_OthersGet404()
    {
        var (agency, source) = await SetUpAsync();
        var admin = await _factory.AdminClientAsync();

        var bad = await admin.PutAsJsonAsync($"/api/admin/sources/{source.Id}", new { name = "", testLimit = 0 }, JsonDefaults.Options);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var body = await bad.Content.ReadAsStringAsync();
        Assert.Contains("testLimit", body);
        Assert.Contains("name", body);

        var ok = await admin.PutAsJsonAsync($"/api/admin/sources/{source.Id}", new { name = "Renamed", testLimit = (int?)null }, JsonDefaults.Options);
        var updated = (await ok.Content.ReadFromJsonAsync<SourceHealthResponse>(JsonDefaults.Options))!;
        Assert.Equal(("Renamed", (int?)null), (updated.Name, updated.TestLimit));
        Assert.Equal(HttpStatusCode.NotFound, (await agency.Owner.PutAsJsonAsync($"/api/admin/sources/{source.Id}", new { name = "X" }, JsonDefaults.Options)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PutAsJsonAsync($"/api/admin/sources/{Guid.NewGuid()}", new { name = "X" }, JsonDefaults.Options)).StatusCode);
    }

    [Fact]
    public async Task Admin_DeletesASource_WithItsListingsAndRuns_NotWhileItSyncs()
    {
        var (agency, source) = await SetUpAsync();
        Serve(Enumerable.Range(1, 4));
        await SyncAsync(agency, source);
        var admin = await _factory.AdminClientAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await agency.Owner.DeleteAsync($"/api/admin/sources/{source.Id}")).StatusCode);

        Assert.Equal(HttpStatusCode.Accepted, (await admin.PostAsync($"/api/admin/sources/{source.Id}/sync", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"/api/admin/sources/{source.Id}")).StatusCode);
        await using (var scope = _factory.Services.CreateAsyncScope())
        await using (var platform = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create())
        {
            await platform.Database.ExecuteSqlAsync($"UPDATE core.jobs SET status = 'Succeeded' WHERE agency_id = {agency.Id}");
        }

        var deleted = await admin.DeleteAsync($"/api/admin/sources/{source.Id}");

        Assert.Equal(4, (await deleted.Content.ReadFromJsonAsync<DeleteSourceResponse>(JsonDefaults.Options))!.ListingsDeleted);
        Assert.Equal((0, 0, 0), (
            await QueryAsync(agency.Id, db => db.Listings.CountAsync()),
            await QueryAsync(agency.Id, db => db.SyncRuns.CountAsync()),
            await QueryAsync(agency.Id, db => db.ListingSources.CountAsync())));
        Assert.True(await QueryAsync(agency.Id, db => db.AuditLog.AnyAsync(a => a.Action == "admin.source_deleted")));
    }

    [Fact]
    public async Task Admin_DeletesAnAgency_OnlyWithItsName_AndEverythingItOwnsGoes()
    {
        var (agency, source) = await SetUpAsync();
        var (other, otherSource) = await SetUpAsync();
        Serve(Enumerable.Range(1, 3));
        await SyncAsync(agency, source);
        await SyncAsync(other, otherSource);
        var admin = await _factory.AdminClientAsync();
        var name = (await QueryAsync(agency.Id, db => db.Agencies.SingleAsync(a => a.Id == agency.Id))).Name;

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.DeleteAsync($"/api/admin/agencies/{agency.Id}?confirmName=wrong")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await agency.Owner.DeleteAsync($"/api/admin/agencies/{agency.Id}?confirmName={Uri.EscapeDataString(name)}")).StatusCode);

        var deleted = await admin.DeleteAsync($"/api/admin/agencies/{agency.Id}?confirmName={Uri.EscapeDataString(name)}");

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        await using var scope = _factory.Services.CreateAsyncScope();
        await using var db = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create();
        Assert.False(await db.Agencies.AnyAsync(a => a.Id == agency.Id));
        Assert.Equal((0, 0, 0), (
            await db.Listings.CountAsync(l => l.AgencyId == agency.Id),
            await db.ListingSources.CountAsync(s => s.AgencyId == agency.Id),
            await db.Memberships.CountAsync(m => m.AgencyId == agency.Id)));
        Assert.Equal(3, await db.Listings.CountAsync(l => l.AgencyId == other.Id));
        Assert.True(await db.AuditLog.AnyAsync(a => a.Action == "admin.agency_deleted" && a.EntityId == agency.Id.ToString()));
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync($"/api/admin/agencies/{agency.Id}?confirmName=x")).StatusCode);
    }

    [Theory]
    [InlineData("USD 250,000", 250_000L, "USD")]
    [InlineData("$1,200", 1_200L, "USD")]
    [InlineData("950000", 950_000L, "USD")]
    [InlineData("1 500 000 EUR", 1_500_000L, "EUR")]
    [InlineData("Price on request", null, null)]
    public void Prices_AreParsed(string text, long? amount, string? currency) =>
        Assert.Equal((amount, currency), WebsiteSource.ParsePrice(text, "USD"));

    [Fact]
    public void Robots_LongestMatchWins_AndOurGroupBeatsTheWildcard()
    {
        var rules = RobotsRules.Parse("""
            User-agent: *
            Disallow: /

            User-agent: BaytReelBot
            Disallow: /property/private
            Allow: /property/
            Disallow: /*?print=1$
            """, "BaytReelBot");

        Assert.True(rules.Allows("/property/50272"));
        Assert.False(rules.Allows("/property/private/1"));
        Assert.False(rules.Allows("/property/1?print=1"));
        Assert.True(rules.Allows("/property/1?print=12"));
        Assert.False(RobotsRules.Parse("User-agent: *\nDisallow: /\n", "BaytReelBot").Allows("/x"));
    }

    [Fact]
    public async Task RawPages_AreDeletedThirtyDaysAfterTheirRun()
    {
        var (agency, source) = await SetUpAsync();
        Serve(Enumerable.Range(1, 4));
        var old = await SyncAsync(agency, source);
        _factory.Time.Advance(TimeSpan.FromDays(25));
        var recent = await SyncAsync(agency, source);
        _factory.Time.Advance(TimeSpan.FromDays(5));

        var externalId = await QueryAsync(agency.Id, db => db.SourceListings.Select(s => s.ExternalId).FirstAsync());
        var name = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(externalId)))[..32] + ".html";
        string Key(SyncRun run) => StorageKeys.For(agency.Id, "sync", run.Id.ToString("N"), name);
        var storage = _factory.Services.GetRequiredService<S3Store>();
        Assert.NotNull(await storage.GetSizeAsync(Key(old), default));

        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var cleanup = ActivatorUtilities.CreateInstance<RawPageCleanup>(scope.ServiceProvider);
            var context = new JobContext(Guid.NewGuid(), RawPageCleanup.JobType, null, 1, 3);
            await cleanup.HandleAsync(new DeleteRawPages(), context, default);
            await cleanup.HandleAsync(new DeleteRawPages(), context, default); // a second run is harmless
        }

        Assert.Null(await storage.GetSizeAsync(Key(old), default));
        Assert.NotNull(await storage.GetSizeAsync(Key(recent), default));
        var runs = await QueryAsync(agency.Id, db => db.SyncRuns.Where(r => r.Id == old.Id || r.Id == recent.Id).ToDictionaryAsync(r => r.Id, r => r.RawPagesDeletedAt));
        Assert.NotNull(runs[old.Id]);
        Assert.Null(runs[recent.Id]);
        Assert.Equal(4, await QueryAsync(agency.Id, db => db.Listings.CountAsync()));
    }
}
