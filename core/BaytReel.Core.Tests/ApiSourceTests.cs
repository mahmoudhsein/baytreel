using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Features.Sources;
using BaytReel.Core.Jobs;
using BaytReel.Core.Listings;
using BaytReel.Core.Sources;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BaytReel.Core.Tests;

/// <summary>An agency's listings API, added by its address and key; the first sync works out the rest with the AI.</summary>
[Collection(ApiCollection.Name)]
public sealed class ApiSourceTests : IAsyncLifetime
{
    private const string Api = "https://api.agency.example";
    private const string Key = "s3cret-key-123";

    private readonly BaytReelApiFactory _factory;
    private readonly FakeWebsite _web = new();

    public ApiSourceTests(ApiFixture fixture)
    {
        _factory = fixture.CreateFactory(services =>
        {
            services.RemoveAll<ISafeFetcher>();
            services.AddSingleton<ISafeFetcher>(_web);
        });
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    private static object Item(int id) => new
    {
        Id = 100 + id,
        Name = $"Apartment {id} with a view",
        Reference = $"CD{id:000000} ",
        Type = "Apartment",
        BusinessTypeName = id % 2 == 0 ? "Rent" : "Sale",
        AreaName = "Achrafieh",
        Pricelbl = "USD 250,000",
        NumberOfBedrooms = 3,
        Agent = new { FullName = "Rami Haddad", PhoneNumber = "+96170123456" },
    };

    private static object Record(int id) => new
    {
        content = new
        {
            Id = 100 + id,
            Name = $"Apartment {id} with a view",
            Description = "Bright flat. Call the owner on 03 123 456.",
            MediaFiles = new[] { new { Url = $"https://cdn.agency.example/{id}/1.jpg" }, new { Url = $"https://cdn.agency.example/{id}/2.jpg" } },
            Agent = new { FullName = "Rami Haddad", Email = "rami@agency.example" },
        },
    };

    /// <summary>
    /// Like the pilot's API: the list is a POST with a pager in the body (3 per page, whatever is asked),
    /// one listing's record is a GET by id, and the key goes in an "apikey" header.
    /// </summary>
    private void ServeApi(int count)
    {
        _web.Api = (method, url, headers, body) =>
        {
            if (!headers.TryGetValue("apikey", out var key) || key != Key)
            {
                return (HttpStatusCode.Unauthorized, """{"message":"no key"}""");
            }

            if (url.AbsolutePath == "/api/Web/v2/Properties/All")
            {
                if (method != HttpMethod.Post)
                {
                    return (HttpStatusCode.MethodNotAllowed, "");
                }

                var page = body is null ? 1 : JsonDocument.Parse(body).RootElement.TryGetProperty("Pager", out var pager) ? pager.GetProperty("PageNumber").GetInt32() : 1;
                var items = Enumerable.Range(1, count).Skip((page - 1) * 3).Take(3).Select(Item).ToArray();
                return (HttpStatusCode.OK, JsonSerializer.Serialize(new
                {
                    content = new { Data = items, PagingInfo = new { PageSize = 3, CurrentPage = page, TotalPages = (count + 2) / 3, Total = count } },
                    Succeeded = true,
                }));
            }

            if (url.AbsolutePath == "/api/Web/Properties" && int.TryParse(System.Web.HttpUtility.ParseQueryString(url.Query)["Id"], out var id) && id - 100 is >= 1 and var n && n <= count)
            {
                return (HttpStatusCode.OK, JsonSerializer.Serialize(Record(id - 100)));
            }

            return (HttpStatusCode.NotFound, "");
        };
    }

    private const string ListAnswer = """
        {"itemsPath":"content.Data","idPath":"Id",
         "paging":{"in":"body","page":"Pager.PageNumber","size":"Pager.PageSize","pageSize":50,"firstPage":1},
         "detailUrl":"/api/Web/Properties?Lang=en&Id={id}","detailItemPath":"content",
         "fields":[
          {"name":"title","path":"Name","pattern":null},
          {"name":"ref","path":"Reference","pattern":null},
          {"name":"price","path":"Pricelbl","pattern":null},
          {"name":"dealType","path":"BusinessTypeName","pattern":null},
          {"name":"category","path":"Type","pattern":null},
          {"name":"location","path":"Agent.FullName","pattern":null},
          {"name":"location","path":"AreaName","pattern":null},
          {"name":"description","path":"Nowhere","pattern":null}],
         "attributes":[{"name":"bedrooms","path":"NumberOfBedrooms","pattern":null}],
         "dealTypeMap":[{"apiWord":"Sale","dealType":"sale"},{"apiWord":"Rent","dealType":"rent"}]}
        """;

    private const string DetailAnswer = """
        {"fields":[
          {"name":"description","path":"Description","pattern":null},
          {"name":"photos","path":"MediaFiles[].Url","pattern":null},
          {"name":"title","path":"Agent.Email","pattern":null}],
         "attributes":[],"dealTypeMap":[]}
        """;

    [Fact]
    public async Task Admin_AddsAnApiByItsAddressAndKey_TheFirstSyncWorksOutPagingAndFieldsWithTheAi()
    {
        var agency = await _factory.CreateAgencyAsync(Products.Product.Fix);
        var admin = await _factory.AdminClientAsync();
        var url = $"/api/admin/agencies/{agency.Id}/sources";

        await (await admin.PostAsJsonAsync(url, new { kind = "api" }, JsonDefaults.Options))
            .AssertValidationErrorAsync("apiUrl", ValidationCodes.Required);
        await (await admin.PostAsJsonAsync(url, new { kind = "api", apiUrl = "not an address" }, JsonDefaults.Options))
            .AssertValidationErrorAsync("apiUrl", ValidationCodes.InvalidUrl);

        var created = await admin.PostAsJsonAsync(url, new { kind = "api", apiUrl = $"{Api}/api/Web/v2/Properties/All?Lang=en", apiKey = Key }, JsonDefaults.Options);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.DoesNotContain(Key, await created.Content.ReadAsStringAsync());
        var source = (await created.Content.ReadFromJsonAsync<SourceHealthResponse>(JsonDefaults.Options))!;
        Assert.Equal(("api.agency.example API", true), (source.Name, source.PermissionOnFile));
        var stored = await QueryAsync(agency.Id, db => db.ListingSources.SingleAsync(s => s.Id == source.Id));
        // The key is stored encrypted, never as typed.
        Assert.DoesNotContain(Key, JsonSerializer.Serialize(stored.Config));
        Assert.True(stored.Config.ContainsKey("apiKeyProtected"));
        Assert.DoesNotContain(Key, await (await admin.GetAsync("/api/admin/sources")).Content.ReadAsStringAsync());

        await NoDelayAsync(agency.Id, source.Id);
        ServeApi(7);
        var asked = _factory.Ai.Requests.Count;
        _factory.Ai.Answer(ListAnswer);
        _factory.Ai.Answer(DetailAnswer);

        var run = await SyncJobAsync(agency.Id, source.Id);

        Assert.Equal((SyncRunStatus.Complete, 7), (run.Status, run.Found));
        var config = (await QueryAsync(agency.Id, db => db.ListingSources.SingleAsync(s => s.Id == source.Id))).Config;
        Assert.Equal("apikey", config["auth"].GetProperty("header").GetString());
        Assert.Equal("POST", config["method"].GetString());
        Assert.Equal("Pager.PageNumber", config["paging"].GetProperty("page").GetString());
        Assert.Equal($"{Api}/api/Web/Properties?Lang=en&Id={{id}}", config["detailUrl"].GetString());
        // Only paths that read something, and never a contact detail.
        Assert.Equal(["category", "dealType", "location", "price", "ref", "title"], config["fields"].EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal("AreaName", config["fields"].GetProperty("location").GetProperty("path").GetString());
        Assert.Equal(["description", "photos"], config["detailFields"].EnumerateObject().Select(p => p.Name).Order());

        var listing = await QueryAsync(agency.Id, db => db.Listings.Include(l => l.Photos).SingleAsync(l => l.Ref == "CD000002"));
        Assert.Equal(("rent", "Apartment 2 with a view", 250_000L, "Achrafieh"), (listing.DealType, listing.Title, listing.PriceAmount, listing.Location));
        Assert.StartsWith("Bright flat.", listing.Description);
        Assert.Equal(2, listing.Photos.Count);
        Assert.Equal(3, listing.Attributes["bedrooms"].GetInt32());

        // Pages came from the body's pager; every listing's record was asked for once.
        Assert.Contains($"POST {Api}/api/Web/v2/Properties/All?Lang=en", _web.Requested);
        Assert.Equal(7 + 2, _web.Requested.Count(r => r.StartsWith($"GET {Api}/api/Web/Properties?", StringComparison.Ordinal)));

        // The AI saw the answers without the key, the agent's name, phone or email.
        var toAi = string.Join("\n", _factory.Ai.Requests.Skip(asked).Select(r => r.User));
        Assert.Contains("Apartment 1 with a view", toAi);
        Assert.Contains("Bright flat", toAi);
        foreach (var secret in new[] { Key, "Rami", "+96170123456", "rami@agency.example", "03 123 456" })
        {
            Assert.DoesNotContain(secret, toAi);
        }
    }

    [Fact]
    public async Task AWrongKey_FailsTheSyncWithAReason()
    {
        var agency = await _factory.CreateAgencyAsync(Products.Product.Fix);
        var admin = await _factory.AdminClientAsync();
        var source = (await (await admin.PostAsJsonAsync($"/api/admin/agencies/{agency.Id}/sources",
                new { kind = "api", apiUrl = $"{Api}/api/Web/v2/Properties/All", apiKey = "wrong" }, JsonDefaults.Options))
            .Content.ReadFromJsonAsync<SourceHealthResponse>(JsonDefaults.Options))!;
        await NoDelayAsync(agency.Id, source.Id);
        ServeApi(3);

        var run = await SyncJobAsync(agency.Id, source.Id);

        Assert.Equal(["fatal:reader_api_key_refused"], run.IncompleteReasons);
    }

    [Theory]
    [InlineData("content.Data", 2)]
    [InlineData("content.Data[].Media[].Url", 3)]
    [InlineData("content.Data[0].Name", 1)]
    [InlineData("content.missing", 0)]
    public void JsonPaths_ReadNestedValues(string path, int count)
    {
        using var doc = JsonDocument.Parse("""
            {"content":{"Data":[{"Name":"A","Media":[{"Url":"u1"},{"Url":"u2"}]},{"Name":"B","Media":[{"Url":"u3"}]}]}}
            """);
        var found = path == "content.Data"
            ? JsonPaths.Elements(doc.RootElement, path).Single().GetArrayLength()
            : JsonPaths.Values(doc.RootElement, new JsonField { Path = path }).Count;
        Assert.Equal(count, found);
    }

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

    private async Task<T> QueryAsync<T>(Guid agencyId, Func<CoreDbContext, Task<T>> query)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agencyId);
        return await query(scope.ServiceProvider.GetRequiredService<CoreDbContext>());
    }
}
