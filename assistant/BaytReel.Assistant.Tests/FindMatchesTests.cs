using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BaytReel.Assistant.Leads;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Jobs;
using BaytReel.Core.Listings;
using BaytReel.Core.Products;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Assistant.Tests;

[Collection(AssistantCollection.Name)]
public sealed class FindMatchesTests(ApiFixture fixture)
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

    private async Task RunAsync(Guid agencyId, Guid leadId, Guid messageId, int attempt = 1)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agencyId);
        await scope.ServiceProvider.GetRequiredService<FindMatchesHandler>()
            .HandleAsync(new FindMatches(leadId, messageId), new JobContext(Guid.NewGuid(), FindMatchesHandler.JobType, agencyId, attempt, 3), default);
    }

    private static async Task<LeadResponse> ReadAsync(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<LeadResponse>(JsonDefaults.Options))!;
    }

    private static string Answer(string? deal, string? category, string? area, long? price, int? bedrooms) =>
        JsonSerializer.Serialize(new { dealType = deal, category, area, maxPrice = price, bedrooms });

    [Fact]
    public async Task AddingALeadWithARequest_StartsASearch_ThatFindsTheFittingListings()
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
        _factory.Ai.Answer(Answer("sale", "Apartment", "Achrafieh", 400_000, 3));

        var created = await ReadAsync(await agency.Owner.PostAsJsonAsync(
            "/api/assistant/leads", new { name = "Nadine", phone = "03 123 456", message = "badde chi 3 ghoraf bel Achrafieh, budget 400k max" }));
        Assert.Equal(LeadSearchState.Searching, created.Search.State);
        await RunAsync(agency.Id, created.Id, created.Messages.Single().Id);

        var lead = await ReadAsync(await agency.Owner.GetAsync($"/api/assistant/leads/{created.Id}"));
        Assert.Equal(LeadSearchState.Done, lead.Search.State);
        Assert.Equal(new LeadWants("sale", "Apartment", "Achrafieh", 400_000, 3), lead.Search.Wants);
        Assert.Equal(["A2", "A1"], lead.Search.Matches.Select(m => m.Ref));
        Assert.Equal(("https://cdn.example.com/A1.jpg", "https://agency.example/property/A1"), (lead.Search.Matches[1].PhotoUrl, lead.Search.Matches[1].ListingUrl));

        // Only the words go to the model: never the lead's name or phone number.
        var request = _factory.Ai.Requests.Last();
        var sent = JsonSerializer.Serialize(request);
        Assert.Contains("badde chi 3 ghoraf", sent);
        Assert.DoesNotContain("Nadine", sent);
        Assert.DoesNotContain("123456", sent);
    }

    [Fact]
    public async Task ANewMessageFromTheLead_SearchesAgain_AndOldJobsAreIgnored_ButTeamMessagesDoNot()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        await SeedAsync(agency.Id, "B1", "rent", "Apartment", "Hamra, Beirut", 1_100, 2);
        await SeedAsync(agency.Id, "B2", "sale", "Apartment", "Jounieh", 150_000, 2);
        _factory.Ai.Answer(Answer("rent", null, "Hamra", null, null));
        var created = await ReadAsync(await agency.Owner.PostAsJsonAsync("/api/assistant/leads", new { message = "rent in Hamra" }));
        await RunAsync(agency.Id, created.Id, created.Messages.Single().Id);

        _factory.Time.Advance(TimeSpan.FromMilliseconds(5));
        var team = await ReadAsync(await agency.Owner.PostAsJsonAsync($"/api/assistant/leads/{created.Id}/messages", new { side = "team", text = "We have one." }));
        Assert.Equal(LeadSearchState.Done, team.Search.State);

        _factory.Time.Advance(TimeSpan.FromMilliseconds(5));
        var asked = await ReadAsync(await agency.Owner.PostAsJsonAsync($"/api/assistant/leads/{created.Id}/messages", new { side = "lead", text = "actually, to buy in Jounieh" }));
        Assert.Equal(LeadSearchState.Searching, asked.Search.State);
        // The first message's job, running late, does nothing; the new message's job replaces the matches.
        await RunAsync(agency.Id, created.Id, created.Messages.Single().Id);
        Assert.Equal(LeadSearchState.Searching, (await ReadAsync(await agency.Owner.GetAsync($"/api/assistant/leads/{created.Id}"))).Search.State);
        _factory.Ai.Answer(Answer("sale", null, "Jounieh", null, null));
        await RunAsync(agency.Id, created.Id, asked.Messages.Last().Id);

        var lead = await ReadAsync(await agency.Owner.GetAsync($"/api/assistant/leads/{created.Id}"));
        Assert.Equal(["B2"], lead.Search.Matches.Select(m => m.Ref));
    }

    [Fact]
    public async Task WhenTheRequestCantBeRead_TheLeadSaysSo_AndStaffCanTryAgain()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        await SeedAsync(agency.Id, "C1", "sale", "Apartment", "Badaro", 250_000, 2);
        _factory.Ai.Fail("provider_error");
        var created = await ReadAsync(await agency.Owner.PostAsJsonAsync("/api/assistant/leads", new { message = "apartment in Badaro" }));
        await RunAsync(agency.Id, created.Id, created.Messages.Single().Id);

        var failed = await ReadAsync(await agency.Owner.GetAsync($"/api/assistant/leads/{created.Id}"));
        Assert.Equal((LeadSearchState.Failed, "provider_error"), (failed.Search.State, failed.Search.Error));

        _factory.Time.Advance(TimeSpan.FromMilliseconds(5));
        var again = await ReadAsync(await agency.Owner.PostAsync($"/api/assistant/leads/{created.Id}/search", null));
        Assert.Equal(LeadSearchState.Searching, again.Search.State);
        _factory.Ai.Answer(Answer(null, null, "Badaro", null, null));
        await RunAsync(agency.Id, created.Id, created.Messages.Single().Id);
        Assert.Equal(["C1"], (await ReadAsync(await agency.Owner.GetAsync($"/api/assistant/leads/{created.Id}"))).Search.Matches.Select(m => m.Ref));

        var empty = await ReadAsync(await agency.Owner.PostAsJsonAsync("/api/assistant/leads", new { name = "No words" }));
        await (await agency.Owner.PostAsync($"/api/assistant/leads/{empty.Id}/search", null)).AssertProblemAsync(HttpStatusCode.Conflict, LeadErrorCodes.NoRequest);
    }

    [Fact]
    public void WhatTheModelSays_IsCheckedBeforeItIsUsed()
    {
        var wants = FindMatchesHandler.Validate(new UnderstoodRequest("lease", "  ", " Hamra ", -5, 99));

        Assert.Equal(new LeadWants(null, null, "Hamra", null, null), wants);
    }

    [Fact]
    public async Task AnotherAgency_NeverSeesTheMatches_AndGetsNotFoundForSearch()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var other = await _factory.CreateAgencyAsync(Product.Assistant);
        await SeedAsync(agency.Id, "D1", "sale", "Apartment", "Badaro", 250_000, 2);
        _factory.Ai.Answer(Answer("sale", null, "Badaro", null, null));
        var created = await ReadAsync(await agency.Owner.PostAsJsonAsync("/api/assistant/leads", new { message = "Badaro" }));
        await RunAsync(agency.Id, created.Id, created.Messages.Single().Id);

        await (await other.Owner.PostAsync($"/api/assistant/leads/{created.Id}/search", null)).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await other.Owner.GetAsync($"/api/assistant/leads/{created.Id}")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }
}
