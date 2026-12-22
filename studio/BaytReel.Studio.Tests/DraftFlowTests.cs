using System.Net;
using System.Text.Json;
using System.Net.Http.Json;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Jobs;
using BaytReel.Core.Products;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Tests.Infrastructure;
using BaytReel.Core.Verticals;
using BaytReel.Core.Verticals.RealEstate;
using BaytReel.Studio.Drafts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Studio.Tests;

[Collection(StudioCollection.Name)]
public sealed class DraftFlowTests(ApiFixture fixture)
{
    private readonly BaytReelApiFactory _factory = fixture.Factory;

    private const string Written = """
        {"title":"2-bedroom apartment for sale in Badaro","titleAr":"شقة غرفتي نوم للبيع في بدارو","dealType":"sale","category":"Apartment",
         "location":"Badaro","priceAmount":210000,
         "attributes":[{"name":"bedrooms","value":"2"},{"name":"size_sqm","value":"130"},{"name":"floor","value":"4"},{"name":"nonsense","value":"x"}],
         "descriptionEn":"A 2-bedroom apartment of 130 m² on the 4th floor in Badaro.","descriptionAr":"شقة من غرفتي نوم بمساحة 130 م² في الطابق الرابع في بدارو."}
        """;

    private async Task WriteAsync(Guid agencyId, Guid draftId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agencyId);
        await scope.ServiceProvider.GetRequiredService<WriteDraftHandler>()
            .HandleAsync(new WriteDraft(draftId), new JobContext(Guid.NewGuid(), WriteDraftHandler.JobType, agencyId, 1, 3), default);
    }

    private static async Task<DraftResponse> ReadAsync(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<DraftResponse>(JsonDefaults.Options))!;
    }

    [Fact]
    public void TheWriterSchema_NeverPutsAnEnumNextToANullableTypeList()
    {
        // The API answers 400 ("Enum value 'sale' does not match declared type ['string', 'null']") for such a schema.
        var vertical = _factory.Services.GetRequiredService<VerticalRegistry>().Get(RealEstateVertical.VerticalId);
        var schema = JsonSerializer.SerializeToElement(DraftWriterTask.For(vertical).OutputSchema);

        static IEnumerable<JsonElement> Nodes(JsonElement e)
        {
            yield return e;
            if (e.ValueKind == JsonValueKind.Object)
            {
                foreach (var child in e.EnumerateObject().SelectMany(p => Nodes(p.Value)))
                {
                    yield return child;
                }
            }
            else if (e.ValueKind == JsonValueKind.Array)
            {
                foreach (var child in e.EnumerateArray().SelectMany(Nodes))
                {
                    yield return child;
                }
            }
        }

        var objects = Nodes(schema).Where(n => n.ValueKind == JsonValueKind.Object).ToList();
        Assert.DoesNotContain(objects, n => n.TryGetProperty("enum", out _) && n.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.Array);
        Assert.DoesNotContain(objects, n => n.TryGetProperty("enum", out var values) && values.EnumerateArray().Any(v => v.ValueKind == JsonValueKind.Null));

        var deal = schema.GetProperty("properties").GetProperty("dealType").GetProperty("anyOf");
        Assert.Equal(["rent", "sale"], deal[0].GetProperty("enum").EnumerateArray().Select(v => v.GetString()).Order());
        Assert.Equal("null", deal[1].GetProperty("type").GetString());
    }

    [Fact]
    public async Task WhenTheModelCallFails_TheDraftOpensForStaff_WithTheReasonAndWhatTheServiceSaid()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Studio);
        var created = await ReadAsync(await agency.Owner.PostAsJsonAsync("/api/studio/drafts", new { note = "villa in Broummana 450k" }));

        _factory.Ai.Fail("provider_error", "AnthropicBadRequestException: output_config.format.schema is not valid");
        await WriteAsync(agency.Id, created.Id);

        var draft = await ReadAsync(await agency.Owner.GetAsync($"/api/studio/drafts/{created.Id}"));
        Assert.Equal(("to_review", true, "provider_error"), (draft.Status, draft.WriterFailed, draft.WriterError));
        Assert.Equal("AnthropicBadRequestException: output_config.format.schema is not valid", draft.WriterDetail);
    }

    [Fact]
    public async Task AnArabiziRentalNote_IsHandedToTheWriter_WithTheGlossaryThatExplainsIt()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Studio);
        const string note = "she2a lal ajar bshamoun el maderes 5 ghoraf mase7t 170 500$ b shaher 3 salaf";
        var created = await ReadAsync(await agency.Owner.PostAsJsonAsync("/api/studio/drafts", new { note }));

        _factory.Ai.Answer("""
            {"title":"5-room apartment for rent in Bshamoun","titleAr":null,"dealType":"rent","category":"Apartment","location":"Bshamoun - Al Madares","priceAmount":500,
             "attributes":[{"name":"bedrooms","value":"5"},{"name":"size_sqm","value":"170"},{"name":"payment_terms","value":"500 per month, 3 months paid in advance"}],
             "descriptionEn":"An apartment for rent in Bshamoun, 170 m².","descriptionAr":null}
            """);
        await WriteAsync(agency.Id, created.Id);

        var request = _factory.Ai.Requests.Last();
        Assert.Contains(note, request.User);
        Assert.Contains("3 salaf", request.System);
        Assert.Contains("mase7t", request.System);
        var draft = await ReadAsync(await agency.Owner.GetAsync($"/api/studio/drafts/{created.Id}"));
        Assert.Equal(("rent", 500L, "to_review"), (draft.DealType, draft.PriceAmount, draft.Status));
        Assert.Equal("500 per month, 3 months paid in advance", draft.Attributes["payment_terms"].GetString());
        Assert.Equal("170", draft.Attributes["size_sqm"].ToString());
    }

    [Fact]
    public async Task ANote_BecomesADraft_StaffEdit_Approve_AndEverythingIsAudited()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Studio);
        var created = await ReadAsync(await agency.Owner.PostAsJsonAsync("/api/studio/drafts", new { note = "badaro 2 bed 130m 4th floor, 210k, new building" }));
        Assert.Equal("writing", created.Status);

        _factory.Ai.Answer(Written);
        await WriteAsync(agency.Id, created.Id);
        var draft = await ReadAsync(await agency.Owner.GetAsync($"/api/studio/drafts/{created.Id}"));

        Assert.Equal(("to_review", "sale", "Badaro", 210000L), (draft.Status, draft.DealType, draft.Location, draft.PriceAmount));
        Assert.Equal(["bedrooms", "floor", "size_sqm"], draft.Attributes.Keys.Order());
        Assert.False(draft.WriterFailed);
        Assert.Empty(draft.Missing);
        // The note reaches the model as data, not in its instructions.
        var request = _factory.Ai.Requests.Last();
        Assert.DoesNotContain("badaro 2 bed", request.System);
        Assert.Contains("badaro 2 bed", request.User);

        var edited = await ReadAsync(await agency.Owner.PutAsJsonAsync($"/api/studio/drafts/{created.Id}", new
        {
            title = "Apartment in Badaro", dealType = "sale", category = "Apartment", location = "Badaro, Pepsi street", priceAmount = 205000,
            attributes = new { bedrooms = 2, size_sqm = 130 }, descriptionEn = "Nice.", descriptionAr = "جميلة.",
        }));
        Assert.Equal((205000L, "Badaro, Pepsi street"), (edited.PriceAmount, edited.Location));
        Assert.Equal(["bedrooms", "size_sqm"], edited.Attributes.Keys.Order());

        var list = await agency.Owner.GetFromJsonAsync<DraftsOverview>("/api/studio/drafts", JsonDefaults.Options);
        Assert.Equal(1, list!.Counts.ToReview);
        Assert.Equal("Apartment in Badaro", Assert.Single(list.Items).Title);

        var made = (await agency.Owner.PostAsync($"/api/studio/drafts/{created.Id}/create-listing", null)).EnsureSuccessStatusCode();
        var result = (await made.Content.ReadFromJsonAsync<CreateListingResponse>(JsonDefaults.Options))!;
        Assert.Equal("ready", result.Draft.Status);
        Assert.Empty(result.Duplicates);
        // BaytReel can't publish to the agency's site, so the synced listings page is untouched.
        Assert.Equal(0, (await agency.Owner.GetFromJsonAsync<JsonElement>("/api/listings", JsonDefaults.Options)).GetProperty("total").GetInt32());
        await (await agency.Owner.PostAsync($"/api/studio/drafts/{created.Id}/reject", null)).AssertProblemAsync(HttpStatusCode.Conflict, StudioErrorCodes.DraftClosed);
        // A ready draft can still be corrected, but not emptied of its required facts.
        await (await agency.Owner.PutAsJsonAsync($"/api/studio/drafts/{created.Id}", new { title = "x" })).AssertProblemAsync(HttpStatusCode.Conflict, StudioErrorCodes.DraftIncomplete);
        var corrected = await ReadAsync(await agency.Owner.PutAsJsonAsync(
            $"/api/studio/drafts/{created.Id}", new { title = "Corrected title", dealType = "sale", category = "Apartment", location = "Badaro", priceAmount = 200000 }));
        Assert.Equal(("ready", "Corrected title", 200000L), (corrected.Status, corrected.Title, corrected.PriceAmount));
        // Pressing the button again re-runs the checks on the corrected draft.
        Assert.Equal("ready", (await (await agency.Owner.PostAsync($"/api/studio/drafts/{created.Id}/create-listing", null)).Content.ReadFromJsonAsync<CreateListingResponse>(JsonDefaults.Options))!.Draft.Status);
        list = await agency.Owner.GetFromJsonAsync<DraftsOverview>("/api/studio/drafts", JsonDefaults.Options);
        Assert.Equal((0, 1), (list!.Counts.ToReview, list.Counts.Ready));

        await using var scope = _factory.Services.CreateAsyncScope();
        await using var db = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create();
        var actions = await db.AuditLog.Where(a => a.AgencyId == agency.Id && a.EntityType == "draft").Select(a => a.Action).ToListAsync();
        Assert.Equal(["studio.draft_created", "studio.draft_edited", "studio.draft_edited", "studio.draft_ready", "studio.draft_ready"], actions.Order());
    }

    [Fact]
    public async Task ADraftMissingRequiredFacts_CannotBecomeAListing_AndRejectingKeepsItOutOfTheInbox()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Studio);
        var created = await ReadAsync(await agency.Owner.PostAsJsonAsync("/api/studio/drafts", new { note = "villa beit mery 3 floors" }));
        _factory.Ai.Answer("""
            {"title":null,"titleAr":null,"dealType":null,"category":"Villa","location":"Beit Mery","priceAmount":null,"attributes":[],"descriptionEn":null,"descriptionAr":null}
            """);
        await WriteAsync(agency.Id, created.Id);

        var draft = await ReadAsync(await agency.Owner.GetAsync($"/api/studio/drafts/{created.Id}"));
        Assert.Equal(["deal_type", "price_amount"], draft.Missing);
        var refused = await agency.Owner.PostAsync($"/api/studio/drafts/{created.Id}/create-listing", null);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var errors = (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors");
        Assert.Equal(["dealType", "priceAmount"], errors.EnumerateObject().Select(p => p.Name).Order());

        Assert.Equal("rejected", (await ReadAsync(await agency.Owner.PostAsync($"/api/studio/drafts/{created.Id}/reject", null))).Status);
        var list = await agency.Owner.GetFromJsonAsync<DraftsOverview>("/api/studio/drafts", JsonDefaults.Options);
        Assert.Empty(list!.Items);
    }

    [Fact]
    public async Task ADraftIsDeletedOnceWritten_NotWhileItIsBeingWritten()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Studio);
        var created = await ReadAsync(await agency.Owner.PostAsJsonAsync("/api/studio/drafts", new { note = "apartment jounieh 2 bed 150k" }));
        await (await agency.Owner.DeleteAsync($"/api/studio/drafts/{created.Id}")).AssertProblemAsync(HttpStatusCode.Conflict, StudioErrorCodes.DraftWriting);

        _factory.Ai.Answer(Written);
        await WriteAsync(agency.Id, created.Id);
        Assert.Equal(HttpStatusCode.NoContent, (await agency.Owner.DeleteAsync($"/api/studio/drafts/{created.Id}")).StatusCode);

        var list = await agency.Owner.GetFromJsonAsync<DraftsOverview>("/api/studio/drafts", JsonDefaults.Options);
        Assert.Empty(list!.Items);
        await using var scope = _factory.Services.CreateAsyncScope();
        await using var db = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create();
        Assert.Contains("studio.draft_deleted", await db.AuditLog.Where(a => a.AgencyId == agency.Id && a.EntityType == "draft").Select(a => a.Action).ToListAsync());
    }

    [Fact]
    public async Task WhenTheWriterFails_TheDraftStillOpensForStaffToFillIn()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Studio);
        var created = await ReadAsync(await agency.Owner.PostAsJsonAsync("/api/studio/drafts", new { note = "apartment jounieh" }));
        _factory.Ai.Fail();
        await WriteAsync(agency.Id, created.Id);

        var draft = await ReadAsync(await agency.Owner.GetAsync($"/api/studio/drafts/{created.Id}"));
        Assert.Equal(("to_review", true), (draft.Status, draft.WriterFailed));
        Assert.Equal(4, draft.Missing.Count);
    }

    [Fact]
    public async Task AnEmptyNote_IsRefused_AndAnotherAgencyGets404()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Studio);
        var other = await _factory.CreateAgencyAsync(Product.Studio);
        Assert.Equal(HttpStatusCode.BadRequest, (await agency.Owner.PostAsJsonAsync("/api/studio/drafts", new { note = "  " })).StatusCode);
        var created = await ReadAsync(await agency.Owner.PostAsJsonAsync("/api/studio/drafts", new { note = "apartment jounieh" }));

        await (await other.Owner.GetAsync($"/api/studio/drafts/{created.Id}")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await other.Owner.PutAsJsonAsync($"/api/studio/drafts/{created.Id}", new { title = "x" })).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await other.Owner.PostAsync($"/api/studio/drafts/{created.Id}/create-listing", null)).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await other.Owner.PostAsync($"/api/studio/drafts/{created.Id}/reject", null)).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await other.Owner.DeleteAsync($"/api/studio/drafts/{created.Id}")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        Assert.Empty((await other.Owner.GetFromJsonAsync<DraftsOverview>("/api/studio/drafts", JsonDefaults.Options))!.Items);
    }
}
