using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BaytReel.Assistant.Leads;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Jobs;
using BaytReel.Core.Listings;
using BaytReel.Core.Products;
using BaytReel.Core.Search;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Assistant.Tests;

[Collection(AssistantCollection.Name)]
public sealed class FindMatchesTests(ApiFixture fixture)
{
    private readonly BaytReelApiFactory _factory = fixture.Factory;

    private async Task SeedAsync(Guid agencyId, string reference, string deal, string category, string location, long? price, int? bedrooms,
        ListingStatus status = ListingStatus.Active, string? pageUrl = null, string? title = null)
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
            Title = title ?? $"{category} in {location}",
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
        // A search that found nothing writes its own reply, so the queued draft answer was never asked for.
        _factory.Ai.Clear();
    }

    private static async Task<LeadResponse> ReadAsync(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<LeadResponse>(JsonDefaults.Options))!;
    }

    /// <summary>The model's two answers for one search: the criteria, then the drafted reply.</summary>
    private void AnswerSearch(string criteria, string reply = "We will check and come back to you.")
    {
        _factory.Ai.Answer(criteria);
        _factory.Ai.Answer(JsonSerializer.Serialize(new { text = reply }));
    }

    private static string Answer(string? deal, string? category, string? area, long? price, int? bedrooms) =>
        JsonSerializer.Serialize(new { dealType = deal, category, area, maxPrice = price, bedrooms });

    [Fact]
    public async Task ABedroomRange_AcceptsEveryCountInIt()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        await SeedAsync(agency.Id, "R1", "sale", "Apartment", "Batroun", 300_000, 3);
        await SeedAsync(agency.Id, "R2", "sale", "Apartment", "Batroun", 310_000, 4);
        await SeedAsync(agency.Id, "R3", "sale", "Apartment", "Batroun", 320_000, 2);
        AnswerSearch(JsonSerializer.Serialize(new { dealType = "sale", category = "Apartment", area = "Batroun", maxPrice = 400_000, bedrooms = 2, bedroomsMax = 3 }), "Two fit.");

        var created = await ReadAsync(await agency.Owner.PostAsJsonAsync(
            "/api/assistant/leads", new { name = "Nadine", phone = "03 123 456", message = "2 or 3 bedrooms in Batroun, max 400k" }));
        await RunAsync(agency.Id, created.Id, created.Messages.Single().Id);

        var lead = await ReadAsync(await agency.Owner.GetAsync($"/api/assistant/leads/{created.Id}"));
        Assert.Equal(new LeadWants("sale", "Apartment", "Batroun", 400_000, 2, 3), lead.Search.Wants);
        Assert.Equal(["R1", "R3"], lead.Search.Matches.Select(m => m.Ref).OrderBy(r => r));
    }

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
        AnswerSearch(Answer("sale", "Apartment", "Achrafieh", 400_000, 3), "عندنا شقتين بالأشرفية: A2 بـ 350,000$ وA1 بـ 380,000$ https://agency.example/property/A1 . بتحب نرتب زيارة؟");

        var created = await ReadAsync(await agency.Owner.PostAsJsonAsync(
            "/api/assistant/leads", new { name = "Nadine", phone = "03 123 456", message = "badde chi 3 ghoraf bel Achrafieh, budget 400k max" }));
        Assert.Equal(LeadSearchState.Searching, created.Search.State);
        await RunAsync(agency.Id, created.Id, created.Messages.Single().Id);

        var lead = await ReadAsync(await agency.Owner.GetAsync($"/api/assistant/leads/{created.Id}"));
        Assert.Equal(LeadSearchState.Done, lead.Search.State);
        Assert.Equal(new LeadWants("sale", "Apartment", "Achrafieh", 400_000, 3), lead.Search.Wants);
        Assert.Equal(["A2", "A1"], lead.Search.Matches.Select(m => m.Ref));
        Assert.Equal(("https://cdn.example.com/A1.jpg", "https://agency.example/property/A1"), (lead.Search.Matches[1].PhotoUrl, lead.Search.Matches[1].ListingUrl));

        Assert.Equal((true, null), (lead.Search.Draft.Text!.Contains("A1"), lead.Search.Draft.Error));

        // Only the words and the listings' facts go to the model: never the lead's name or phone number.
        var sent = JsonSerializer.Serialize(_factory.Ai.Requests.ToArray());
        Assert.Contains("badde chi 3 ghoraf", sent);
        Assert.Contains("Achrafieh, Beirut", sent);
        Assert.DoesNotContain("Nadine", sent);
        Assert.DoesNotContain("123456", sent);
    }

    [Fact]
    public async Task ANewMessageFromTheLead_SearchesAgain_AndOldJobsAreIgnored_ButTeamMessagesDoNot()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        await SeedAsync(agency.Id, "B1", "rent", "Apartment", "Hamra, Beirut", 1_100, 2);
        await SeedAsync(agency.Id, "B2", "sale", "Apartment", "Jounieh", 150_000, 2);
        AnswerSearch(Answer("rent", null, "Hamra", null, null));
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
        AnswerSearch(Answer("sale", null, "Jounieh", null, null));
        await RunAsync(agency.Id, created.Id, asked.Messages.Last().Id);

        var lead = await ReadAsync(await agency.Owner.GetAsync($"/api/assistant/leads/{created.Id}"));
        Assert.Equal(["B2"], lead.Search.Matches.Select(m => m.Ref));
    }

    [Fact]
    public async Task ASecondMessage_KeepsWhatTheLeadAlreadySaid_AndOnlyChangesWhatIsNew()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        await SeedAsync(agency.Id, "D1", "rent", "Apartment", "Dbayeh, Metn", 2_000, 3);
        await SeedAsync(agency.Id, "D2", "sale", "Apartment", "Dbayeh, Metn", 450_000, 4);
        await SeedAsync(agency.Id, "D3", "rent", "Apartment", "Kaslik, Keserwan", 2_500, 4);
        AnswerSearch(Answer("rent", "Apartment", "Dbaye", null, 2));
        var created = await ReadAsync(await agency.Owner.PostAsJsonAsync("/api/assistant/leads", new { message = "I want a 2-bedroom to rent in Dbaye" }));
        await RunAsync(agency.Id, created.Id, created.Messages.Single().Id);

        // "Dbaye" finds "Dbayeh"; no 2-bedroom exists, so the closest in the same area and deal type are shown as alternatives.
        var first = await ReadAsync(await agency.Owner.GetAsync($"/api/assistant/leads/{created.Id}"));
        Assert.Equal(["D1"], first.Search.Matches.Select(m => m.Ref));
        Assert.Contains("alternatives", JsonSerializer.Serialize(_factory.Ai.Requests.ToArray()));

        _factory.Time.Advance(TimeSpan.FromMilliseconds(5));
        AnswerSearch(Answer(null, null, null, null, 4));
        var asked = await ReadAsync(await agency.Owner.PostAsJsonAsync($"/api/assistant/leads/{created.Id}/messages", new { side = "lead", text = "4 bedroom?" }));
        await RunAsync(agency.Id, created.Id, asked.Messages.Last().Id);

        // Still renting in Dbayeh: only the bedrooms changed. The Kaslik rental and the Dbayeh sale are not shown.
        var lead = await ReadAsync(await agency.Owner.GetAsync($"/api/assistant/leads/{created.Id}"));
        Assert.Equal(new LeadWants("rent", "Apartment", "Dbaye", null, 4), lead.Search.Wants);
        Assert.Equal(["D1"], lead.Search.Matches.Select(m => m.Ref));
    }

    [Fact]
    public void ExplicitlyUnrestrictedCriteria_AreAnswered_AndCanBeSetAgain()
    {
        var earlier = new LeadWants("sale", "Apartment", "Batroun", 200_000, 2, 3);
        var cleared = FindMatchesHandler.Merge(earlier, new LeadWants(null, null, null, null, null,
            Unrestricted: ["budget", "bedrooms"]), newSearch: false);
        Assert.Null(cleared.MaxPrice);
        Assert.Null(cleared.Bedrooms);
        Assert.Null(cleared.BedroomsMax);
        Assert.Equal("Batroun", cleared.Area);
        Assert.Empty(NoResultReplies.Missing(cleared));

        var changed = FindMatchesHandler.Merge(cleared, new LeadWants(null, null, "Jounieh", 120_000, 3), newSearch: false);
        Assert.Equal(new LeadWants("sale", "Apartment", "Jounieh", 120_000, 3), changed);
        Assert.Empty(NoResultReplies.Missing(changed));

        var fresh = FindMatchesHandler.Merge(changed, new LeadWants(null, null, "Hamra", null, null), newSearch: true);
        Assert.Equal(new LeadWants(null, null, "Hamra", null, null), fresh);
        Assert.Contains("budget", NoResultReplies.Missing(fresh));
    }

    [Fact]
    public async Task AMessageAfterALongSilence_StartsANewSearch_WithoutTheOldCriteria()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        await SeedAsync(agency.Id, "S1", "sale", "Apartment", "Hamra, Beirut", 300_000, 4);
        AnswerSearch(Answer("rent", "Apartment", "Dbaye", null, 2));
        var created = await ReadAsync(await agency.Owner.PostAsJsonAsync("/api/assistant/leads", new { message = "rent in Dbaye, 2 bedrooms" }));
        await RunAsync(agency.Id, created.Id, created.Messages.Single().Id);

        // Make the first message old (moving the shared test clock would end every other test's sessions).
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agency.Id);
            var assistant = scope.ServiceProvider.GetRequiredService<BaytReel.Assistant.Data.AssistantDbContext>();
            var first = await assistant.LeadMessages.SingleAsync(m => m.LeadId == created.Id);
            first.CreatedAt -= FindMatchesHandler.ConversationWindow + TimeSpan.FromHours(1);
            await assistant.SaveChangesAsync();
        }

        _factory.Time.Advance(TimeSpan.FromMilliseconds(5));
        AnswerSearch(Answer(null, null, null, null, 4));
        var asked = await ReadAsync(await agency.Owner.PostAsJsonAsync($"/api/assistant/leads/{created.Id}/messages", new { side = "lead", text = "4 bedroom?" }));
        await RunAsync(agency.Id, created.Id, asked.Messages.Last().Id);

        var lead = await ReadAsync(await agency.Owner.GetAsync($"/api/assistant/leads/{created.Id}"));
        Assert.Equal(new LeadWants(null, null, null, null, 4), lead.Search.Wants);
    }

    [Fact]
    public async Task Cheaper_LowersTheEarlierBudgetByFifteenPercent_AndWithNoBudgetAsksForOne()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        await SeedAsync(agency.Id, "C1", "sale", "Apartment", "Hamra, Beirut", 380_000, 2);
        await SeedAsync(agency.Id, "C2", "sale", "Apartment", "Hamra, Beirut", 330_000, 2);
        AnswerSearch(Answer("sale", "Apartment", "Hamra", 400_000, null));
        var created = await ReadAsync(await agency.Owner.PostAsJsonAsync("/api/assistant/leads", new { message = "apartment in Hamra up to 400k" }));
        await RunAsync(agency.Id, created.Id, created.Messages.Single().Id);
        Assert.Equal(["C2", "C1"], (await ReadAsync(await agency.Owner.GetAsync($"/api/assistant/leads/{created.Id}"))).Search.Matches.Select(m => m.Ref));

        _factory.Time.Advance(TimeSpan.FromMilliseconds(5));
        AnswerSearch(JsonSerializer.Serialize(new { dealType = (string?)null, category = (string?)null, area = (string?)null, maxPrice = (long?)null, bedrooms = (int?)null, adjustment = "cheaper" }));
        var asked = await ReadAsync(await agency.Owner.PostAsJsonAsync($"/api/assistant/leads/{created.Id}/messages", new { side = "lead", text = "something cheaper?" }));
        await RunAsync(agency.Id, created.Id, asked.Messages.Last().Id);

        // 400,000 less 15% is 340,000: only the 330,000 apartment fits.
        var lead = await ReadAsync(await agency.Owner.GetAsync($"/api/assistant/leads/{created.Id}"));
        Assert.Equal(340_000, lead.Search.Wants!.MaxPrice);
        Assert.Equal(["C2"], lead.Search.Matches.Select(m => m.Ref));
    }

    [Fact]
    public void RelativeChanges_NeedSomethingEarlierToAdjust()
    {
        var earlier = new LeadWants("rent", "Apartment", "Dbaye", 2_000, 2);

        var wants = FindMatchesHandler.Merge(earlier, new LeadWants(null, null, null, null, null));
        Assert.Null(FindMatchesHandler.Adjust(ref wants, earlier, "cheaper"));
        Assert.Equal(1_700, wants.MaxPrice);
        Assert.Null(FindMatchesHandler.Adjust(ref wants, earlier, "bigger"));
        Assert.Equal(3, wants.Bedrooms);

        // A number in the new message wins over the adjustment.
        var given = FindMatchesHandler.Merge(earlier, new LeadWants(null, null, null, 1_500, null));
        Assert.Null(FindMatchesHandler.Adjust(ref given, earlier, "cheaper"));
        Assert.Equal(1_500, given.MaxPrice);

        // Nothing earlier to adjust: ask.
        var none = new LeadWants(null, null, null, null, null);
        Assert.Equal("budget", FindMatchesHandler.Adjust(ref none, null, "cheaper"));
        Assert.Equal("bedrooms", FindMatchesHandler.Adjust(ref none, null, "bigger"));
        Assert.Equal(340_000, AdjustedBudget(400_000));
    }

    private static long? AdjustedBudget(long budget)
    {
        var earlier = new LeadWants(null, null, null, budget, null);
        var wants = earlier;
        FindMatchesHandler.Adjust(ref wants, earlier, "cheaper");
        return wants.MaxPrice;
    }

    [Fact]
    public async Task WithNothingToRent_TheClosestInTheSameAreaAreOffered_EvenForSale_AndSpellingsFindEachOther()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        await SeedAsync(agency.Id, "K1", "sale", "Apartment", "Kfar Melki, Metn", 180_000, 2);
        await SeedAsync(agency.Id, "K2", "sale", "Apartment", "Mokhtara, Chouf", 150_000, 3);
        AnswerSearch(Answer("rent", "House", "Kfarmelki", 300, 2));
        var created = await ReadAsync(await agency.Owner.PostAsJsonAsync("/api/assistant/leads", new { message = "Kfarmelki, bet, girften nom, 300$ belchaher" }));
        await RunAsync(agency.Id, created.Id, created.Messages.Single().Id);

        var lead = await ReadAsync(await agency.Owner.GetAsync($"/api/assistant/leads/{created.Id}"));
        Assert.Equal(["K1"], lead.Search.Matches.Select(m => m.Ref));
        Assert.Contains("for sale", JsonSerializer.Serialize(_factory.Ai.Requests.ToArray()));

        Assert.Contains("mokhtar", PropertySearchService.AreaSpellings("Mochtara"));
        Assert.Contains("kfarmelk", PropertySearchService.AreaSpellings("Kfarmelki"));
    }

    [Fact]
    public async Task LocationMatchesWholeComponents_AndRequiresAnyDistrictQualifier()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        await SeedAsync(agency.Id, "H1", "sale", "Apartment", "Hamra, Beirut", 200_000, 3);
        await SeedAsync(agency.Id, "H2", "sale", "Apartment", "Qornet El Hamra, Metn", 150_000, 3);
        await SeedAsync(agency.Id, "H3", "sale", "Apartment", "Achrafieh, Beirut", 180_000, 3, title: "Apartment near Hamra");
        await SeedAsync(agency.Id, "H4", "sale", "Apartment", "Hamra, Akkar", 190_000, 3);
        await SeedAsync(agency.Id, "H5", "sale", "Apartment", "Kfar Melki, Metn", 220_000, 3);
        await SeedAsync(agency.Id, "H6", "sale", "Apartment", "Dbayeh, Metn", 230_000, 3);

        await using var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agency.Id);
        var search = scope.ServiceProvider.GetRequiredService<IPropertySearchService>();
        async Task<string[]> Refs(string area) => (await search.SearchAsync(
            new PropertySearchQuery("sale", "Apartment", area, 250_000, 3, 10), default)).Select(m => m.Ref ?? "").ToArray();

        Assert.Equal(["H4", "H1"], await Refs("Hamra"));
        Assert.Equal(["H1"], await Refs("Hamra, Beirut"));
        Assert.Equal(["H1"], await Refs("Hamra Beirut"));
        Assert.Equal(["H3", "H1"], await Refs("Beirut"));
        Assert.Equal(["H2"], await Refs("Qornet El Hamra"));
        Assert.Equal(["H5"], await Refs("Kfarmelki"));
        Assert.Equal(["H6"], await Refs("Dbaye"));
    }

    [Fact]
    public void PlaceNames_FindTheirOtherSpellings()
    {
        Assert.Contains("dbay", PropertySearchService.AreaSpellings("Dbayeh"));
        Assert.Contains("dbay", PropertySearchService.AreaSpellings("Dbaye"));
        Assert.Contains("dbai", PropertySearchService.AreaSpellings("Dbaye"));
        Assert.Contains("ashraf", PropertySearchService.AreaSpellings("Achrafieh"));
        Assert.Equal(new LeadWants("rent", "Apartment", "Dbaye", null, 4),
            FindMatchesHandler.Merge(new LeadWants("rent", "Apartment", "Dbaye", null, 2), new LeadWants(null, null, null, null, 4)));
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
        AnswerSearch(Answer(null, null, "Badaro", null, null));
        await RunAsync(agency.Id, created.Id, created.Messages.Single().Id);
        Assert.Equal(["C1"], (await ReadAsync(await agency.Owner.GetAsync($"/api/assistant/leads/{created.Id}"))).Search.Matches.Select(m => m.Ref));

        var empty = await ReadAsync(await agency.Owner.PostAsJsonAsync("/api/assistant/leads", new { name = "No words" }));
        await (await agency.Owner.PostAsync($"/api/assistant/leads/{empty.Id}/search", null)).AssertProblemAsync(HttpStatusCode.Conflict, LeadErrorCodes.NoRequest);
    }

    [Fact]
    public async Task ADraftThatMentionsSomethingNotFound_IsThrownAway_ButTheMatchesStay()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        await SeedAsync(agency.Id, "E1", "sale", "Apartment", "Badaro", 250_000, 2);
        AnswerSearch(Answer("sale", null, "Badaro", null, null), "We have E1 for $199,000, call 03 123 456.");
        var created = await ReadAsync(await agency.Owner.PostAsJsonAsync("/api/assistant/leads", new { message = "Badaro" }));
        await RunAsync(agency.Id, created.Id, created.Messages.Single().Id);

        var lead = await ReadAsync(await agency.Owner.GetAsync($"/api/assistant/leads/{created.Id}"));
        Assert.Equal((LeadSearchState.Done, null, "check_failed"), (lead.Search.State, lead.Search.Draft.Text, lead.Search.Draft.Error));
        Assert.Equal(["E1"], lead.Search.Matches.Select(m => m.Ref));
    }

    [Fact]
    public async Task WhenTheReplyCantBeDrafted_TheMatchesStayAndTheLeadSaysWhy()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        await SeedAsync(agency.Id, "F1", "sale", "Apartment", "Badaro", 250_000, 2);
        _factory.Ai.Answer(Answer("sale", null, "Badaro", null, null));
        _factory.Ai.Fail("provider_error");
        var created = await ReadAsync(await agency.Owner.PostAsJsonAsync("/api/assistant/leads", new { message = "Badaro" }));
        await RunAsync(agency.Id, created.Id, created.Messages.Single().Id);

        var lead = await ReadAsync(await agency.Owner.GetAsync($"/api/assistant/leads/{created.Id}"));
        Assert.Equal((LeadSearchState.Done, null, "provider_error"), (lead.Search.State, lead.Search.Draft.Text, lead.Search.Draft.Error));
        Assert.Single(lead.Search.Matches);
    }

    [Fact]
    public async Task CopyingTheReply_IsAudited_AndAnotherAgencyGetsNotFound()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Assistant);
        var other = await _factory.CreateAgencyAsync(Product.Assistant);
        var created = await ReadAsync(await agency.Owner.PostAsJsonAsync("/api/assistant/leads", new { name = "Georges" }));

        Assert.Equal(HttpStatusCode.NoContent, (await agency.Owner.PostAsync($"/api/assistant/leads/{created.Id}/draft-copied", null)).StatusCode);
        await (await other.Owner.PostAsync($"/api/assistant/leads/{created.Id}/draft-copied", null)).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);

        await using var scope = _factory.Services.CreateAsyncScope();
        await using var db = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create();
        Assert.Contains("assistant.reply_copied", await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.ToListAsync(
            db.AuditLog.Where(a => a.AgencyId == agency.Id && a.EntityType == "lead").Select(a => a.Action)));
    }

    private static PropertyMatch Match(string reference, long price, string? url = null) =>
        new(Guid.NewGuid(), reference, "Apartment", "sale", "Apartment", "Achrafieh", price, "USD", null, 3, null, url);

    [Theory]
    [InlineData("A1 for $380,000: https://agency.example/property/A1.", true)]
    [InlineData("A-1 at 380.000 USD", true)]
    [InlineData("A1 بـ ٣٨٠٬٠٠٠", true)]
    [InlineData("Up to 400k is fine, we have A1 at 380,000", true)]
    [InlineData("We have 3 bedrooms in A1", true)]
    [InlineData("We have CD143282 for you", false)]
    [InlineData("A1 is $350,000", false)]
    [InlineData("See https://other.example/x", false)]
    [InlineData("Call us on 03123456", false)]
    [InlineData("Around 300k maybe", false)]
    public void TheReplyCheck_AllowsOnlyWhatTheSearchFound(string text, bool allowed)
    {
        var matches = new[] { Match("A1", 380_000, "https://agency.example/property/A1") };

        Assert.Equal(allowed, ReplyChecker.IsAllowed(text, matches, 400_000));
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
        AnswerSearch(Answer("sale", null, "Badaro", null, null));
        var created = await ReadAsync(await agency.Owner.PostAsJsonAsync("/api/assistant/leads", new { message = "Badaro" }));
        await RunAsync(agency.Id, created.Id, created.Messages.Single().Id);

        await (await other.Owner.PostAsync($"/api/assistant/leads/{created.Id}/search", null)).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await other.Owner.GetAsync($"/api/assistant/leads/{created.Id}")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
    }
}
