using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Jobs;
using BaytReel.Core.Products;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Tests.Infrastructure;
using BaytReel.Studio.Drafts;
using BaytReel.Studio.Inbound;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Studio.Tests;

[Collection(StudioCollection.Name)]
public sealed class InboundEmailTests(ApiFixture fixture) : IAsyncLifetime
{
    private const string Domain = "in.test";
    private const string Password = "s3cret";

    private readonly BaytReelApiFactory _factory = fixture.CreateFactory(("Studio:InboxDomain", Domain), ("Studio:Inbound:Password", Password), ("Studio:Inbound:Enabled", "true"));

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    private static readonly byte[] Photo = [0xFF, 0xD8, 0xFF, 0xE0, .. new byte[10_000]];
    private static readonly byte[] Voice = [0x1A, 0x45, 0xDF, 0xA3, 0x9F, 0x42, 0x86, 0x81, 0x01, 0x42, 0xF7, 0x81];

    private const string Written = """
        {"title":"2-bedroom apartment for sale in Badaro","titleAr":null,"dealType":"sale","category":"Apartment","location":"Badaro","priceAmount":210000,
         "attributes":[{"name":"bedrooms","value":"2"}],"descriptionEn":"A 2-bedroom apartment in Badaro.","descriptionAr":null}
        """;

    private static object Attachment(string name, string type, byte[] bytes) =>
        new { Name = name, ContentType = type, Content = Convert.ToBase64String(bytes), ContentLength = bytes.Length };

    private static Dictionary<string, object?> Mail(
        string to, string from, string messageId, string subject = "Badaro apartment", string? text = "2 bed in Badaro, 210k", params object[] attachments) =>
        new()
        {
            ["MessageID"] = messageId,
            ["OriginalRecipient"] = to,
            ["ToFull"] = new[] { new { Email = to } },
            ["From"] = from,
            ["FromFull"] = new { Email = from, Name = "Sender" },
            ["Subject"] = subject,
            ["TextBody"] = text,
            ["Attachments"] = attachments,
        };

    private async Task<HttpResponseMessage> PostAsync(object mail, string? password = Password)
    {
        var client = _factory.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Post, InboundEmailEndpoints.Path)
        {
            Content = new StringContent(JsonSerializer.Serialize(mail), Encoding.UTF8, "application/json"),
        };
        if (password is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"postmark:{password}")));
        }

        return await client.SendAsync(request);
    }

    /// <summary>Runs the agency's queued mail jobs the way the worker does, without touching other tests' jobs.</summary>
    private async Task ProcessAsync(Guid agencyId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        List<Job> jobs;
        await using (var db = scope.ServiceProvider.GetRequiredService<IPlatformDb>().Create())
        {
            jobs = await db.Jobs.AsNoTracking()
                .Where(j => j.AgencyId == agencyId && j.Type == ProcessInboundEmailHandler.JobType).OrderBy(j => j.CreatedAt).ToListAsync();
        }

        foreach (var job in jobs)
        {
            await using var jobScope = _factory.Services.CreateAsyncScope();
            jobScope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agencyId);
            var payload = JsonSerializer.Deserialize<ProcessInboundEmail>(job.Payload, JsonDefaults.Options)!;
            await jobScope.ServiceProvider.GetRequiredService<ProcessInboundEmailHandler>()
                .HandleAsync(payload, new JobContext(job.Id, job.Type, agencyId, 1, 3), default);
        }
    }

    private async Task WriteAsync(Guid agencyId, Guid draftId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agencyId);
        await scope.ServiceProvider.GetRequiredService<WriteDraftHandler>()
            .HandleAsync(new WriteDraft(draftId), new JobContext(Guid.NewGuid(), WriteDraftHandler.JobType, agencyId, 1, 3), default);
    }

    private static async Task<DraftsOverview> OverviewAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<DraftsOverview>("/api/studio/drafts", JsonDefaults.Options))!;

    private static async Task<DraftResponse> DraftAsync(HttpClient client, Guid id) =>
        (await client.GetFromJsonAsync<DraftResponse>($"/api/studio/drafts/{id}", JsonDefaults.Options))!;

    [Fact]
    public async Task AColleaguesForwardedMail_BecomesADraft_WithItsPictures_AndGetsWritten()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Studio);
        var mail = Mail(
            $"{agency.Slug}@{Domain}", agency.OwnerEmail.ToUpperInvariant(), "msg-1", "Badaro apartment", "badaro 2 bed 210k",
            Attachment("front.jpg", "image/jpeg", Photo),
            Attachment("renamed.jpg", "image/jpeg", Encoding.UTF8.GetBytes(new string('x', 10_000))),
            Attachment("logo.png", "image/png", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]),
            Attachment("note.webm", "audio/webm", Voice),
            Attachment("brochure.pdf", "application/pdf", Encoding.ASCII.GetBytes("%PDF-1.7 not read")));

        Assert.Equal(HttpStatusCode.OK, (await PostAsync(mail)).StatusCode);
        await ProcessAsync(agency.Id);

        var overview = await OverviewAsync(agency.Owner);
        var item = Assert.Single(overview.Items);
        Assert.Equal(("to_review", 1, 0), (item.Status, overview.Counts.ToReview, overview.Counts.Held));
        Assert.Equal("Owner", item.From);

        var created = await DraftAsync(agency.Owner, item.Id);
        Assert.Equal(("email", "writing"), (created.Source, created.Status));
        Assert.Equal("Subject: Badaro apartment\n\nbadaro 2 bed 210k", created.Note);
        Assert.Single(created.Photos);
        Assert.NotNull(created.VoiceNote);

        _factory.Speech.Transcript = "four floors";
        _factory.Ai.Answer(Written);
        await WriteAsync(agency.Id, created.Id);
        var draft = await DraftAsync(agency.Owner, created.Id);
        Assert.Equal(("to_review", "Badaro", 210000L), (draft.Status, draft.Location, draft.PriceAmount));
        Assert.Contains("badaro 2 bed 210k", _factory.Ai.Requests.Last().User);
        Assert.DoesNotContain("badaro 2 bed 210k", _factory.Ai.Requests.Last().System);

        using var http = new HttpClient();
        Assert.Equal(Photo, await http.GetByteArrayAsync(draft.Photos[0].Url));
    }

    [Fact]
    public async Task AMailFromSomeoneOutsideTheTeam_IsHeld_UntilStaffReleaseOrDiscardIt()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Studio);
        var outsider = TestEmails.Next();
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(Mail($"{agency.Slug}@{Domain}", outsider, "msg-held", text: "villa in Broummana"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(Mail($"{agency.Slug}@{Domain}", outsider, "msg-held-2", text: "second one"))).StatusCode);
        await ProcessAsync(agency.Id);

        var overview = await OverviewAsync(agency.Owner);
        Assert.Equal((0, 2), (overview.Counts.ToReview, overview.Counts.Held));
        Assert.All(overview.Items, i => Assert.Equal(("held", outsider), (i.Status, i.From)));

        var held = await DraftAsync(agency.Owner, overview.Items[0].Id);
        Assert.Equal(("held", outsider), (held.Status, held.SenderEmail));
        var edit = await agency.Owner.PutAsJsonAsync($"/api/studio/drafts/{held.Id}", new { title = "x" });
        Assert.Equal(HttpStatusCode.Conflict, edit.StatusCode);

        var other = await _factory.CreateAgencyAsync(Product.Studio);
        Assert.Equal(HttpStatusCode.NotFound, (await other.Owner.PostAsync($"/api/studio/drafts/{held.Id}/release", null)).StatusCode);

        var released = await agency.Owner.PostAsync($"/api/studio/drafts/{held.Id}/release", null);
        released.EnsureSuccessStatusCode();
        Assert.Equal("writing", (await released.Content.ReadFromJsonAsync<DraftResponse>(JsonDefaults.Options))!.Status);
        Assert.Equal(HttpStatusCode.Conflict, (await agency.Owner.PostAsync($"/api/studio/drafts/{held.Id}/release", null)).StatusCode);

        var discarded = await agency.Owner.PostAsync($"/api/studio/drafts/{overview.Items[1].Id}/reject", null);
        discarded.EnsureSuccessStatusCode();
        Assert.Equal((1, 0), ((await OverviewAsync(agency.Owner)).Counts.ToReview, (await OverviewAsync(agency.Owner)).Counts.Held));
    }

    [Fact]
    public async Task AMailThatFailedTheSenderCheck_IsHeldEvenWhenItClaimsToBeAColleague()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Studio);
        var mail = Mail($"{agency.Slug}@{Domain}", agency.OwnerEmail, "msg-spf");
        mail["Headers"] = new[] { new { Name = "Received-SPF", Value = "Fail (sender not allowed)" } };
        await PostAsync(mail);
        await ProcessAsync(agency.Id);

        Assert.Equal(("held", 1), ((await OverviewAsync(agency.Owner)).Items.Single().Status, (await OverviewAsync(agency.Owner)).Counts.Held));
    }

    [Fact]
    public async Task ADeliveredTwice_IsOneDraft()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Studio);
        var mail = Mail($"{agency.Slug.ToUpperInvariant()}+tag@{Domain}", agency.OwnerEmail, "msg-twice");
        mail["OriginalRecipient"] = $"{agency.Slug}+tag@{Domain}";
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(mail)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(mail)).StatusCode);
        await ProcessAsync(agency.Id);
        await ProcessAsync(agency.Id);

        Assert.Single((await OverviewAsync(agency.Owner)).Items);
    }

    [Fact]
    public async Task AMailWithOnlyHtml_UsesItsText_AndOneWithNothingToReadMakesNoDraft()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Studio);
        var html = Mail($"{agency.Slug}@{Domain}", agency.OwnerEmail, "msg-html", subject: "", text: null);
        html["HtmlBody"] = "<html><head><style>p{color:red}</style></head><body><p>Flat in <b>Hamra</b></p><p>150k &amp; negotiable</p></body></html>";
        await PostAsync(html);
        await PostAsync(Mail($"{agency.Slug}@{Domain}", agency.OwnerEmail, "msg-empty", subject: "", text: "  "));
        await ProcessAsync(agency.Id);

        var item = Assert.Single((await OverviewAsync(agency.Owner)).Items);
        var draft = await DraftAsync(agency.Owner, item.Id);
        Assert.Contains("Flat in Hamra", draft.Note);
        Assert.Contains("150k & negotiable", draft.Note);
        Assert.DoesNotContain("color", draft.Note);
    }

    [Fact]
    public async Task TheWebhook_NeedsItsSecret_AndIgnoresUnknownAddresses()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Studio);
        var mail = Mail($"{agency.Slug}@{Domain}", agency.OwnerEmail, "msg-auth");
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(mail, password: null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PostAsync(mail, password: "wrong")).StatusCode);

        // Postmark must not retry mail we don't want: unknown address, another domain, an agency without Studio.
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(Mail($"nobody-here@{Domain}", agency.OwnerEmail, "msg-1"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(Mail($"{agency.Slug}@elsewhere.test", agency.OwnerEmail, "msg-2"))).StatusCode);
        var fixOnly = await _factory.CreateAgencyAsync(Product.Fix);
        Assert.Equal(HttpStatusCode.OK, (await PostAsync(Mail($"{fixOnly.Slug}@{Domain}", fixOnly.OwnerEmail, "msg-3"))).StatusCode);
        await ProcessAsync(agency.Id);
        await ProcessAsync(fixOnly.Id);
        Assert.Empty((await OverviewAsync(agency.Owner)).Items);

        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync("[1]")).StatusCode);
    }

    [Fact]
    public async Task EmailIntake_IsDisabledByDefaultEvenWithCredentialsConfigured()
    {
        await using var disabled = fixture.CreateFactory(("Studio:InboxDomain", Domain), ("Studio:Inbound:Password", Password));
        var agency = await disabled.CreateAgencyAsync(Product.Studio);
        var response = await disabled.CreateClient().PostAsync(InboundEmailEndpoints.Path, JsonContent.Create(new { }));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Null((await OverviewAsync(agency.Owner)).InboxAddress);
    }

    [Fact]
    public async Task WithoutASecretOrDomain_TheWebhookIsNotThere()
    {
        await using var bare = fixture.CreateFactory(("Studio:InboxDomain", Domain), ("Studio:Inbound:Enabled", "true"));
        var response = await bare.CreateClient().PostAsync(InboundEmailEndpoints.Path, JsonContent.Create(new { }));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
