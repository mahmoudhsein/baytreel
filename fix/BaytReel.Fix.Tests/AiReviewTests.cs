using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BaytReel.Core.Ai;
using BaytReel.Core.Checks;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Jobs;
using BaytReel.Core.Listings;
using BaytReel.Core.Products;
using BaytReel.Core.Sources;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Tests.Infrastructure;
using BaytReel.Fix.AiReview;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Fix.Tests;

[Collection(FixCollection.Name)]
public sealed class AiReviewTests(ApiFixture fixture)
{
    private readonly BaytReelApiFactory _factory = fixture.Factory;

    private async Task<T> InAgencyAsync<T>(Guid agencyId, Func<IServiceProvider, Task<T>> work)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agencyId);
        return await work(scope.ServiceProvider);
    }

    private Task<Guid> UpsertAsync(Guid agencyId, ListingSource source, string reference, string title, string description, int? bedrooms, int? floor = null) =>
        InAgencyAsync(agencyId, async services =>
        {
            // Listings are reviewed (and answered) in id order, and ids follow the clock.
            _factory.Time.Advance(TimeSpan.FromSeconds(1));
            var content = new ListingContent
            {
                Ref = reference,
                DealType = "sale",
                Category = "Apartment",
                Title = title,
                Description = description,
                PriceAmount = 250_000,
                PriceCurrency = "USD",
                PricePeriod = PricePeriod.Total,
                Location = "Achrafieh",
                Attributes = new[] { ("bedrooms", bedrooms), ("floor", floor) }.Where(a => a.Item2 is not null)
                    .ToDictionary(a => a.Item1, a => JsonSerializer.SerializeToElement(a.Item2)),
            };
            var result = await services.GetRequiredService<ListingStore>()
                .UpsertFromSourceAsync(source, new SourceItem(reference, $"https://agency.example/p/{reference}", null, content), default);
            return result.ListingId;
        });

    private Task RunJobsAsync(Guid agencyId, Guid runId) => InAgencyAsync(agencyId, async services =>
    {
        await services.GetRequiredService<SubmitAiReviewHandler>()
            .HandleAsync(new SubmitAiReview(runId), new JobContext(Guid.NewGuid(), SubmitAiReviewHandler.JobType, agencyId, 1, 3), default);
        var collect = services.GetRequiredService<CollectAiReviewHandler>();
        var context = new JobContext(Guid.NewGuid(), CollectAiReviewHandler.JobType, agencyId, 1, 3);
        await collect.HandleAsync(new CollectAiReview(runId, 1), context, default);
        await collect.HandleAsync(new CollectAiReview(runId, 1), context, default); // a second run is harmless
        return 0;
    });

    private Task<List<Finding>> AiFindingsAsync(Guid agencyId) => InAgencyAsync(agencyId, services =>
        services.GetRequiredService<CoreDbContext>().Findings.AsNoTracking().Where(f => f.Source == FindingSource.Ai).OrderBy(f => f.CheckCode).ToListAsync());

    [Fact]
    public async Task AiReview_SendsABatch_KeepsOnlyIssuesTheTextProves_AndReReviewsOnlyChangedListings()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var source = await InAgencyAsync(agency.Id, async services =>
        {
            var db = services.GetRequiredService<CoreDbContext>();
            var s = new ListingSource { Id = Guid.NewGuid(), Kind = ListingSourceKind.Website, Name = "Website", CreatedAt = DateTimeOffset.UtcNow };
            db.ListingSources.Add(s);
            await db.SaveChangesAsync();
            return s;
        });
        var first = await UpsertAsync(agency.Id, source, "AR1", "Apartmnt for sale in Achrafieh", "Bright flat with 3 bedrooms on the 5th floor. Spacious.", 2);
        var second = await UpsertAsync(agency.Id, source, "AR2", "Apartment for sale in Achrafieh", "Nice flat.", 2);
        var third = await UpsertAsync(agency.Id, source, "AR3", "Villa in Broummana", "Villa with garden.", null, floor: 0);
        // A rule already reported the price: the AI's word on it is left out.
        await InAgencyAsync(agency.Id, async services =>
        {
            var db = services.GetRequiredService<CoreDbContext>();
            db.Findings.Add(new Finding
            {
                Id = Guid.NewGuid(), ListingId = first, CheckCode = "price_outlier", Kind = FindingKind.Likely, Severity = FindingSeverity.Serious,
                Field = "price_amount", Fingerprint = "rule-price", CreatedAt = DateTimeOffset.UtcNow,
            });
            return await db.SaveChangesAsync();
        });

        await (await agency.Owner.PostAsJsonAsync("/api/fix/ai-review", new { limit = 0 })).AssertValidationErrorAsync("limit", ValidationCodes.OutOfRange);

        var run = (await (await agency.Owner.PostAsJsonAsync("/api/fix/ai-review", new { })).Content.ReadFromJsonAsync<AiReviewRunResponse>(JsonDefaults.Options))!;
        Assert.Equal(AiReviewStatus.Queued, run.Status);
        await (await agency.Owner.PostAsJsonAsync("/api/fix/ai-review", new { })).AssertProblemAsync(HttpStatusCode.Conflict, AiReviewEndpoints.Running);

        var asked = _factory.Ai.Requests.Count;
        _factory.Ai.Answer("""
            {"issues":[
              {"type":"mismatch","field":"attributes.bedrooms","quote":"3 bedrooms","suggestedValue":"3"},
              {"type":"missing_detail","field":"attributes.floor","quote":"on the 5th floor","suggestedValue":"5"},
              {"type":"typo","field":"title","quote":"Apartmnt","suggestedValue":"Apartment for sale in Achrafieh"},
              {"type":"mismatch","field":"price_amount","quote":"Bright flat","suggestedValue":"300000"},
              {"type":"missing_detail","field":"attributes.size_sqm","quote":"Spacious","suggestedValue":"200"},
              {"type":"mismatch","field":"category","quote":"a lovely villa","suggestedValue":"Villa"},
              {"type":"missing_detail","field":"attributes.owner_phone","quote":"Bright flat","suggestedValue":"03 123 456"},
              {"type":"missing_detail","field":"attributes.view","quote":"Bright flat","suggestedValue":"Bright"}]}
            """);
        _factory.Ai.Answer("""{"issues":[]}""");
        _factory.Ai.Answer("not json");
        await RunJobsAsync(agency.Id, run.Id);

        // The listing went to the AI as data, with the field names in the task text and the rule's report named.
        var request = _factory.Ai.Requests.ElementAt(asked);
        Assert.Contains("<data name=\"description\">", request.User);
        Assert.Contains("price_outlier on price_amount", request.User);

        var done = (await agency.Owner.GetFromJsonAsync<AiReviewOverview>("/api/fix/ai-review", JsonDefaults.Options))!.Latest!;
        Assert.Equal((AiReviewStatus.Done, 3, 0, 3, 1), (done.Status, done.Listings, done.Unchanged, done.Raised, done.Failed));
        var findings = await AiFindingsAsync(agency.Id);
        Assert.Equal(
            [("ai_mismatch", "attributes.bedrooms", (string?)"2", "3"), ("ai_missing_detail", "attributes.floor", null, "5"), ("ai_typo", "title", "Apartmnt for sale in Achrafieh", "Apartment for sale in Achrafieh")],
            findings.Select(f => (f.CheckCode, f.Field!, f.CurrentValue, f.SuggestedValue!)));
        Assert.All(findings, f => Assert.Equal((FindingKind.Likely, first), (f.Kind, f.ListingId)));
        Assert.Equal("on the 5th floor", findings[1].Params["quote"]);
        // One ledger row per listing, at batch price, written once although the results were read twice.
        var calls = await InAgencyAsync(agency.Id, services =>
            services.GetRequiredService<CoreDbContext>().AiCalls.AsNoTracking().Where(c => c.Task == ListingReviewTask.Name).ToListAsync());
        Assert.Equal(3, calls.Count);
        Assert.All(calls, c => Assert.True(c.Batch));
        Assert.Equal([first.ToString("N"), second.ToString("N"), third.ToString("N")], calls.Select(c => c.RelatedId).Order());

        // The reviewer rejects the typo; then the description changes (no floor any more).
        var typo = findings.Single(f => f.CheckCode == "ai_typo");
        (await agency.Owner.PostAsJsonAsync($"/api/fix/findings/{typo.Id}/decision", new { action = "reject" })).EnsureSuccessStatusCode();
        await UpsertAsync(agency.Id, source, "AR1", "Apartmnt for sale in Achrafieh", "Bright flat with 3 bedrooms. Spacious.", 2);

        // A missing-detail finding raised before for a field no listing carries is resolved by the next run.
        var parking = await InAgencyAsync(agency.Id, async services =>
        {
            var db = services.GetRequiredService<CoreDbContext>();
            var f = new Finding
            {
                Id = Guid.NewGuid(), ListingId = second, CheckCode = ListingReviewRules.MissingDetail, Kind = FindingKind.Likely, Severity = FindingSeverity.Missing,
                Source = FindingSource.Ai, Field = "attributes.parking_spaces", SuggestedValue = "2", Fingerprint = "old-parking", CreatedAt = DateTimeOffset.UtcNow,
            };
            db.Findings.Add(f);
            await db.SaveChangesAsync();
            return f.Id;
        });

        // Only the changed listing and the one without an answer go again.
        var again = (await (await agency.Owner.PostAsJsonAsync("/api/fix/ai-review", new { })).Content.ReadFromJsonAsync<AiReviewRunResponse>(JsonDefaults.Options))!;
        _factory.Ai.Answer("""
            {"issues":[
              {"type":"mismatch","field":"attributes.bedrooms","quote":"3 bedrooms","suggestedValue":"3"},
              {"type":"typo","field":"title","quote":"Apartmnt","suggestedValue":"Apartment for sale in Achrafieh"}]}
            """);
        _factory.Ai.Answer("""{"issues":[]}""");
        await RunJobsAsync(agency.Id, again.Id);

        var second2 = (await agency.Owner.GetFromJsonAsync<AiReviewOverview>("/api/fix/ai-review", JsonDefaults.Options))!.Latest!;
        Assert.Equal((AiReviewStatus.Done, 2, 1, 0, 0), (second2.Status, second2.Listings, second2.Unchanged, second2.Raised, second2.Failed));
        var after = await AiFindingsAsync(agency.Id);
        Assert.Equal(FindingStatus.Resolved, after.Single(f => f.Id == parking).Status);
        after = after.Where(f => f.Id != parking).ToList();
        Assert.Equal(
            [("ai_mismatch", FindingStatus.Open), ("ai_missing_detail", FindingStatus.Resolved), ("ai_typo", FindingStatus.Rejected)],
            after.Select(f => (f.CheckCode, f.Status)));

        // Another agency sees only its own reviews.
        var other = await _factory.CreateAgencyAsync(Product.Fix);
        Assert.Null((await other.Owner.GetFromJsonAsync<AiReviewOverview>("/api/fix/ai-review", JsonDefaults.Options))!.Latest);
    }

    [Fact]
    public async Task AiReview_IsHiddenWithoutFix_AndABudgetThatIsSpentFailsTheRunWithTheReason()
    {
        var without = await _factory.CreateAgencyAsync();
        await (await without.Owner.GetAsync("/api/fix/ai-review")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);

        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        await _factory.SeedFixAsync(agency.Id, "AB1");
        await InAgencyAsync(agency.Id, async services =>
        {
            var db = services.GetRequiredService<CoreDbContext>();
            db.AiCalls.Add(new AiCall
            {
                Id = Guid.NewGuid(), CreatedAt = _factory.Time.GetUtcNow(), Task = "x", PromptVersion = "v1", Provider = "fake", Model = "m",
                CostUsd = 1_000, Outcome = AiCallOutcome.Ok,
            });
            return await db.SaveChangesAsync();
        });

        var run = (await (await agency.Owner.PostAsJsonAsync("/api/fix/ai-review", new { limit = 1 })).Content.ReadFromJsonAsync<AiReviewRunResponse>(JsonDefaults.Options))!;
        await RunJobsAsync(agency.Id, run.Id);

        var failed = (await agency.Owner.GetFromJsonAsync<AiReviewOverview>("/api/fix/ai-review", JsonDefaults.Options))!.Latest!;
        Assert.Equal((AiReviewStatus.Failed, "ai_budget_exceeded"), (failed.Status, failed.Error));
    }

    [Fact]
    public void AMoreSpecificKind_IsNotAMismatch_ButAnotherKindIs()
    {
        var vertical = new BaytReel.Core.Verticals.RealEstate.RealEstateVertical();
        var listing = new Listing
        {
            Id = Guid.NewGuid(), Vertical = vertical.Id, Category = "Apartment", ContentHash = "x",
            Title = "370 sqm Duplex in Ballouneh", Description = "A villa-style home with a garden.",
            Attributes = new() { ["property_type"] = JsonSerializer.SerializeToElement("apartment") },
        };
        ListingIssue Issue(string field, string quote, string value) => new("mismatch", field, quote, value);

        var duplex = ListingReviewRules.Check(listing, new ListingReviewAnswer(
            [Issue("attributes.property_type", "370 sqm Duplex in Ballouneh", "duplex"), Issue("category", "Duplex in Ballouneh", "Duplex")]),
            vertical, new HashSet<string>());
        var villa = ListingReviewRules.Check(listing, new ListingReviewAnswer(
            [Issue("attributes.property_type", "A villa-style home", "villa")]), vertical, new HashSet<string>());

        Assert.Empty(duplex);
        Assert.Equal(("attributes.property_type", "apartment", "villa"), (villa.Single().Field, villa.Single().CurrentValue, villa.Single().SuggestedValue));
        Assert.False(vertical.Consistent("property_type", "duplex", "penthouse"));
    }

    [Fact]
    public async Task TheQueue_TagsAiReviewedListings_AndFiltersByIt()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var (reviewed, _, _) = await _factory.SeedFixAsync(agency.Id, "AQ1");
        var (notYet, _, _) = await _factory.SeedFixAsync(agency.Id, "AQ2");
        await InAgencyAsync(agency.Id, async services =>
        {
            var fix = services.GetRequiredService<BaytReel.Fix.Data.FixDbContext>();
            fix.AiReviewedListings.Add(new AiReviewedListing
            {
                ListingId = reviewed, ContentHash = "x", PromptVersion = ListingReviewTask.PromptVersion, RunId = Guid.NewGuid(), ReviewedAt = DateTimeOffset.UtcNow,
            });
            return await fix.SaveChangesAsync();
        });

        var all = await agency.Owner.GetFromJsonAsync<BaytReel.Fix.Proposals.QueuePage>("/api/fix/queue", JsonDefaults.Options);
        var yes = await agency.Owner.GetFromJsonAsync<BaytReel.Fix.Proposals.QueuePage>("/api/fix/queue?aiReviewed=true", JsonDefaults.Options);
        var no = await agency.Owner.GetFromJsonAsync<BaytReel.Fix.Proposals.QueuePage>("/api/fix/queue?aiReviewed=false", JsonDefaults.Options);

        Assert.Equal([(reviewed, true), (notYet, false)], all!.Items.Select(i => (i.ListingId, i.AiReviewed)).OrderBy(i => !i.AiReviewed));
        Assert.Equal([reviewed], yes!.Items.Select(i => i.ListingId));
        Assert.Equal((1, notYet), (no!.Total, no.Items.Single().ListingId));
    }

    [Fact]
    public void ARentStatedForAYear_IsNotAMismatch_ButAnotherPriceIs()
    {
        var vertical = new BaytReel.Core.Verticals.RealEstate.RealEstateVertical();
        Listing Rent(string text, PricePeriod? period = PricePeriod.Monthly) => new()
        {
            Id = Guid.NewGuid(), Vertical = vertical.Id, DealType = "rent", PriceAmount = 2_500, PricePeriod = period, ContentHash = "x",
            Title = "Apartment for rent in Achrafieh", Description = text,
        };
        List<AiFindingDraft> Check(Listing l, string quote, string value) => ListingReviewRules.Check(
            l, new ListingReviewAnswer([new ListingIssue("mismatch", "price_amount", quote, value)]), vertical, new HashSet<string>());

        // Twelve times the monthly rent without saying the period: the price stays, a person is asked to state the period.
        var unclear = Assert.Single(Check(Rent("Rent Price : 30,000$"), "Rent Price : 30,000$", "30000"));
        Assert.Equal((ListingReviewRules.RentPeriod, FindingKind.Verify, "price_period", (string?)null), (unclear.Code, unclear.Kind, unclear.Field, unclear.SuggestedValue));
        Assert.Empty(Check(Rent("30,000$ per year"), "30,000$ per year", "30000"));
        // A yearly figure that isn't exactly twelve months (a discount for paying the year).
        Assert.Empty(Check(Rent("Yearly rent 28,000$ paid upfront"), "Yearly rent 28,000$", "28000"));
        Assert.Empty(Check(Rent("الإيجار السنوي 28,000$"), "الإيجار السنوي 28,000$", "28000"));
        // A different monthly figure is still reported.
        Assert.Single(Check(Rent("Rent: 2,800$ per month"), "Rent: 2,800$ per month", "2800"));
    }

    private static List<AiFindingDraft> Review(string description, string field, string quote, string value, long? size = 555, string? location = "Broumana", string type = "mismatch")
    {
        var vertical = new BaytReel.Core.Verticals.RealEstate.RealEstateVertical();
        var listing = new Listing
        {
            Id = Guid.NewGuid(), Vertical = vertical.Id, Category = "Apartment", ContentHash = "x", DealType = "sale", PriceAmount = 250_000,
            Title = "Apartment for sale", Description = description, Location = location,
            Attributes = size is { } s ? new() { ["size_sqm"] = JsonSerializer.SerializeToElement(s) } : [],
        };
        return ListingReviewRules.Check(listing, new ListingReviewAnswer([new ListingIssue(type, field, quote, value)]), vertical, new HashSet<string>());
    }

    [Fact]
    public void ASize_IsAFixWhenTheTextProvesIt_AndACheckWithNoNumberWhenATerraceOrGardenIsNamed()
    {
        var clear = Assert.Single(Review("An apartment of 700 sqm, bright.", "attributes.size_sqm", "700 sqm", "700"));
        Assert.Equal((FindingKind.Likely, "700"), (clear.Kind, clear.SuggestedValue));

        // 220 sqm apartment, 200 sqm basement, 400 sqm garden: the field (555) may be the total, so nobody guesses a number.
        var ambiguous = Assert.Single(Review("A 220 sqm apartment with an additional 200 sqm basement and a 400 sqm garden.", "attributes.size_sqm", "220 sqm", "220"));
        Assert.Equal((FindingKind.Verify, (string?)null, "555"), (ambiguous.Kind, ambiguous.SuggestedValue, ambiguous.CurrentValue));
    }

    [Fact]
    public void RoundingAndSpellingVariantsTheSiteUses_AreNotReported()
    {
        // 6,461 against 6,462 m² is rounding; 1,106 against 1,100 too.
        Assert.Empty(Review("Land of 6462 sqm.", "attributes.size_sqm", "6462 sqm", "6462", size: 6461));
        Assert.Empty(Review("A flat of 1100 sqm.", "attributes.size_sqm", "1100 sqm", "1100", size: 1106));
        Assert.Single(Review("A flat of 1200 sqm.", "attributes.size_sqm", "1200 sqm", "1200", size: 1106));
        // The site spells the place both ways.
        Assert.Empty(Review("Located in Broummana, high above the sea.", "location", "Broummana", "Broummana"));
        Assert.Single(Review("Located in Antelias, close to the sea.", "location", "Antelias", "Antelias"));
    }

    [Fact]
    public async Task TheQueue_FiltersByWhatToDo_FixOrCheck()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var (listing, _, _) = await _factory.SeedFixAsync(agency.Id, "AF1");

        // The title finding has a value to apply (fix); the outdated one needs a person (check).
        var fix = await agency.Owner.GetFromJsonAsync<BaytReel.Fix.Proposals.QueuePage>("/api/fix/queue?action=fix&code=title_format", JsonDefaults.Options);
        var check = await agency.Owner.GetFromJsonAsync<BaytReel.Fix.Proposals.QueuePage>("/api/fix/queue?action=check&code=title_format", JsonDefaults.Options);
        var checkOutdated = await agency.Owner.GetFromJsonAsync<BaytReel.Fix.Proposals.QueuePage>("/api/fix/queue?action=check&code=possibly_outdated", JsonDefaults.Options);
        var fixOutdated = await agency.Owner.GetFromJsonAsync<BaytReel.Fix.Proposals.QueuePage>("/api/fix/queue?action=fix&code=possibly_outdated", JsonDefaults.Options);

        Assert.Equal([listing], fix!.Items.Select(i => i.ListingId));
        Assert.Empty(check!.Items);
        Assert.Equal([listing], checkOutdated!.Items.Select(i => i.ListingId));
        Assert.Empty(fixOutdated!.Items);
        await (await agency.Owner.GetAsync("/api/fix/queue?action=sure")).AssertValidationErrorAsync("action", ValidationCodes.Unsupported);
    }

    [Fact]
    public async Task AfterASync_AnAgencyWithFixGetsOneAutomaticReviewBehindTheRuleChecks_AndOthersGetNone()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Fix);
        var without = await _factory.CreateAgencyAsync();

        async Task<List<AiReviewRun>> SyncFinishedAsync(Guid agencyId) => await InAgencyAsync(agencyId, async services =>
        {
            foreach (var listener in services.GetServices<ISyncFinishedListener>().OfType<AiReviewAfterSync>())
            {
                await listener.OnSyncFinishedAsync(new SyncRun { Id = Guid.CreateVersion7(), AgencyId = agencyId }, default);
            }

            return await services.GetRequiredService<BaytReel.Fix.Data.FixDbContext>().AiReviewRuns.AsNoTracking().ToListAsync();
        });

        var runs = await SyncFinishedAsync(agency.Id);
        var run = Assert.Single(runs);
        Assert.Equal(AiReviewStatus.Queued, run.Status);
        Assert.Equal(Guid.Empty, run.RequestedByUserId);

        // A second sync while the review is still waiting does not start another.
        Assert.Single(await SyncFinishedAsync(agency.Id));

        Assert.Empty(await SyncFinishedAsync(without.Id));
    }
}
