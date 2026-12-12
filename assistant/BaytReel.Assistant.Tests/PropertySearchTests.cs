using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BaytReel.Assistant.Leads;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Listings;
using BaytReel.Core.Products;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Assistant.Tests;

[Collection(AssistantCollection.Name)]
public sealed class PropertySearchTests(ApiFixture fixture)
{
    private readonly BaytReelApiFactory _factory = fixture.Factory;

    private async Task SeedAsync(Guid agencyId, string reference, string deal, string category, string location, long? price, int? bedrooms,
        ListingStatus status = ListingStatus.Active, string? pageUrl = null)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agencyId);
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        var now = DateTimeOffset.UtcNow;
        var source = new ListingSource { Id = Guid.NewGuid(), Kind = ListingSourceKind.Website, Name = $"Website {Guid.NewGuid():N}", CreatedAt = now };
        var listing = new Listing
        {
            Id = Guid.NewGuid(),
            Vertical = "real_estate",
            Ref = reference,
            Status = status,
            DealType = deal,
            Category = category,
            Title = $"{category} in {location}",
            PriceAmount = price,
            PriceCurrency = "USD",
            Location = location,
            ContentHash = Guid.NewGuid().ToString("N"),
            FirstSeenAt = now,
            LastSeenAt = now,
            UpdatedAt = now,
            Attributes = bedrooms is null ? [] : new() { ["bedrooms"] = JsonSerializer.SerializeToElement(bedrooms.Value) },
        };
        listing.Photos.Add(new ListingPhoto { Id = Guid.NewGuid(), AgencyId = agencyId, ListingId = listing.Id, Position = 0, SourceUrl = $"https://cdn.example.com/{reference}.jpg" });
        db.ListingSources.Add(source);
        db.Listings.Add(listing);
        await db.SaveChangesAsync();
        if (pageUrl is not null)
        {
            db.SourceListings.Add(new SourceListing { Id = Guid.NewGuid(), SourceId = source.Id, ExternalId = reference, ListingId = listing.Id, SourceUrl = pageUrl, FirstSeenAt = now, LastSeenAt = now });
            await db.SaveChangesAsync();
        }
    }

    private static async Task<FindPropertiesResponse> FindAsync(HttpClient client, object request)
    {
        var response = await client.PostAsJsonAsync("/api/assistant/search", request);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<FindPropertiesResponse>(JsonDefaults.Options))!;
    }

    [Fact]
    public async Task Search_FindsOnlyActiveListingsThatFit_CheapestFirst_WithPhotoAndPageLink()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        await SeedAsync(agency.Id, "A1", "sale", "Apartment", "Achrafieh, Beirut", 380_000, 3, pageUrl: "https://agency.example/property/A1");
        await SeedAsync(agency.Id, "A2", "sale", "Apartment", "Achrafieh, Beirut", 350_000, 3);
        await SeedAsync(agency.Id, "A3", "sale", "Apartment", "Achrafieh, Beirut", 500_000, 3);
        await SeedAsync(agency.Id, "A4", "sale", "Apartment", "Achrafieh, Beirut", 300_000, 2);
        await SeedAsync(agency.Id, "A5", "rent", "Apartment", "Achrafieh, Beirut", 1_000, 3);
        await SeedAsync(agency.Id, "A6", "sale", "Villa", "Achrafieh, Beirut", 390_000, 3);
        await SeedAsync(agency.Id, "A7", "sale", "Apartment", "Jounieh", 200_000, 3);
        await SeedAsync(agency.Id, "A8", "sale", "Apartment", "Achrafieh, Beirut", 310_000, 3, ListingStatus.Removed);

        var result = await FindAsync(agency.Owner, new { dealType = "sale", category = "apartment", area = "achrafieh", maxPrice = 400_000, bedrooms = 3 });

        Assert.Equal(["A2", "A1"], result.Matches.Select(m => m.Ref));
        var first = result.Matches[1];
        Assert.Equal(("https://cdn.example.com/A1.jpg", "https://agency.example/property/A1", 3), (first.PhotoUrl, first.ListingUrl, first.Bedrooms));
        Assert.Null(result.Matches[0].ListingUrl);
    }

    [Fact]
    public async Task Search_ReturnsThreeByDefault_AndTreatsPercentAsText()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        for (var i = 0; i < 5; i++)
        {
            await SeedAsync(agency.Id, $"B{i}", "rent", "Apartment", "Hamra, Beirut", 1_000 + i, 2);
        }

        Assert.Equal(3, (await FindAsync(agency.Owner, new { })).Matches.Count);
        Assert.Equal(5, (await FindAsync(agency.Owner, new { take = 10 })).Matches.Count);
        Assert.Empty((await FindAsync(agency.Owner, new { area = "%" })).Matches);
    }

    [Fact]
    public async Task Search_NeverShowsAnotherAgenciesListings_AndNeedsTheProduct()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var other = await _factory.CreateAgencyAsync(Product.Assistant);
        await SeedAsync(agency.Id, "C1", "sale", "Apartment", "Badaro", 250_000, 2);

        Assert.Empty((await FindAsync(other.Owner, new { area = "Badaro" })).Matches);
        var fixOnly = await _factory.CreateAgencyAsync(Product.Fix);
        await (await fixOnly.Owner.PostAsJsonAsync("/api/assistant/search", new { })).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }

    [Fact]
    public async Task Search_RefusesBadInput()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);

        Assert.Equal(HttpStatusCode.BadRequest, (await agency.Owner.PostAsJsonAsync("/api/assistant/search", new { dealType = "lease" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await agency.Owner.PostAsJsonAsync("/api/assistant/search", new { maxPrice = -1 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await agency.Owner.PostAsJsonAsync("/api/assistant/search", new { take = 11 })).StatusCode);
    }
}
