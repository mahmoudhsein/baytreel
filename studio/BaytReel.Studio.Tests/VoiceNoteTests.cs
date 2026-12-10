using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using BaytReel.Core.Common;
using BaytReel.Core.Jobs;
using BaytReel.Core.Products;
using BaytReel.Core.Speech;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Tests.Infrastructure;
using BaytReel.Studio.Drafts;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Studio.Tests;

[Collection(StudioCollection.Name)]
public sealed class VoiceNoteTests(ApiFixture fixture)
{
    private readonly BaytReelApiFactory _factory = fixture.Factory;

    private static readonly byte[] Webm = [0x1A, 0x45, 0xDF, 0xA3, 0x9F, 0x42, 0x86, 0x81, 0x01, 0x42, 0xF7, 0x81];

    private const string Written = """
        {"title":"2-bedroom apartment for sale in Badaro","titleAr":null,"dealType":"sale","category":"Apartment","location":"Badaro","priceAmount":210000,
         "attributes":[{"name":"bedrooms","value":"2"}],"descriptionEn":"A 2-bedroom apartment in Badaro.","descriptionAr":null}
        """;

    private async Task<(VoiceNoteUploadResponse Upload, HttpResponseMessage Complete)> UploadAsync(TestAgency agency, byte[] bytes, string contentType = "audio/webm")
    {
        var start = await agency.Owner.PostAsJsonAsync("/api/studio/voice-notes", new { contentType, sizeBytes = bytes.Length });
        start.EnsureSuccessStatusCode();
        var upload = (await start.Content.ReadFromJsonAsync<VoiceNoteUploadResponse>(JsonDefaults.Options))!;
        using var http = new HttpClient();
        var put = new ByteArrayContent(bytes);
        put.Headers.ContentType = new MediaTypeHeaderValue(upload.ContentType);
        (await http.PutAsync(upload.UploadUrl, put)).EnsureSuccessStatusCode();
        return (upload, await agency.Owner.PostAsync($"/api/studio/voice-notes/{upload.Id}/complete", null));
    }

    private async Task WriteAsync(Guid agencyId, Guid draftId, int attempt = 1)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agencyId);
        await scope.ServiceProvider.GetRequiredService<WriteDraftHandler>()
            .HandleAsync(new WriteDraft(draftId), new JobContext(Guid.NewGuid(), WriteDraftHandler.JobType, agencyId, attempt, 3), default);
    }

    private static async Task<DraftResponse> ReadAsync(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<DraftResponse>(JsonDefaults.Options))!;
    }

    [Fact]
    public async Task AVoiceNote_IsTranscribed_AndTheDraftIsWrittenFromItWithoutATypedNote()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Studio);
        var (upload, complete) = await UploadAsync(agency, Webm);
        complete.EnsureSuccessStatusCode();

        var created = await ReadAsync(await agency.Owner.PostAsJsonAsync("/api/studio/drafts", new { voiceNoteId = upload.Id }));
        Assert.Equal(("writing", ""), (created.Status, created.Note));
        Assert.NotNull(created.VoiceNote);

        _factory.Speech.Transcript = "badaro two bedrooms two hundred ten thousand dollars";
        _factory.Ai.Answer(Written);
        await WriteAsync(agency.Id, created.Id);

        var draft = await ReadAsync(await agency.Owner.GetAsync($"/api/studio/drafts/{created.Id}"));
        Assert.Equal(("to_review", "Badaro", 210000L), (draft.Status, draft.Location, draft.PriceAmount));
        Assert.Equal("badaro two bedrooms two hundred ten thousand dollars", draft.Transcript);
        Assert.Null(draft.WriterError);
        var request = _factory.Ai.Requests.Last();
        Assert.Contains("badaro two bedrooms", request.User);
        Assert.DoesNotContain("badaro two bedrooms", request.System);
        using var http = new HttpClient();
        Assert.Equal(Webm, await http.GetByteArrayAsync(draft.VoiceNote!.Url));
    }

    [Fact]
    public async Task WhenSpeechIsNotSetUp_ADraftWithANoteStillGetsWritten_AndOneWithoutOpensEmpty()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Studio);
        _factory.Speech.Failure = new SpeechUnavailableException("not_configured", false, "off");
        try
        {
            var (withNote, _) = await UploadAsync(agency, Webm);
            var typed = await ReadAsync(await agency.Owner.PostAsJsonAsync("/api/studio/drafts", new { note = "badaro 2 bed 210k", voiceNoteId = withNote.Id }));
            _factory.Ai.Answer(Written);
            await WriteAsync(agency.Id, typed.Id);
            var draft = await ReadAsync(await agency.Owner.GetAsync($"/api/studio/drafts/{typed.Id}"));
            Assert.Equal(("to_review", "speech_not_configured", "Badaro"), (draft.Status, draft.WriterError, draft.Location));

            var (only, _) = await UploadAsync(agency, Webm);
            var spoken = await ReadAsync(await agency.Owner.PostAsJsonAsync("/api/studio/drafts", new { voiceNoteId = only.Id }));
            var aiCalls = _factory.Ai.Requests.Count;
            await WriteAsync(agency.Id, spoken.Id);
            draft = await ReadAsync(await agency.Owner.GetAsync($"/api/studio/drafts/{spoken.Id}"));
            Assert.Equal(("to_review", "speech_not_configured"), (draft.Status, draft.WriterError));
            Assert.Equal(4, draft.Missing.Count);
            Assert.Equal(aiCalls, _factory.Ai.Requests.Count); // nothing to read, so no model call
        }
        finally
        {
            _factory.Speech.Failure = null;
        }
    }

    [Fact]
    public async Task ABusySpeechService_IsRetriedLater_ThenGivenUpOn()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Studio);
        var (upload, _) = await UploadAsync(agency, Webm);
        var created = await ReadAsync(await agency.Owner.PostAsJsonAsync("/api/studio/drafts", new { voiceNoteId = upload.Id }));
        _factory.Speech.Failure = new SpeechUnavailableException("unavailable", true, "busy");
        try
        {
            await Assert.ThrowsAsync<SpeechUnavailableException>(() => WriteAsync(agency.Id, created.Id, attempt: 1));
            Assert.Equal("writing", (await ReadAsync(await agency.Owner.GetAsync($"/api/studio/drafts/{created.Id}"))).Status);

            await WriteAsync(agency.Id, created.Id, attempt: 3);
            var draft = await ReadAsync(await agency.Owner.GetAsync($"/api/studio/drafts/{created.Id}"));
            Assert.Equal(("to_review", "speech_unavailable"), (draft.Status, draft.WriterError));
        }
        finally
        {
            _factory.Speech.Failure = null;
        }
    }

    [Fact]
    public async Task AFileThatIsNotTheClaimedRecording_IsRefused_AndAnotherAgencyGets404()
    {
        var agency = await _factory.CreateAgencyAsync(Product.Studio);
        var other = await _factory.CreateAgencyAsync(Product.Studio);
        var (_, wrong) = await UploadAsync(agency, "<html>not audio</html>"u8.ToArray());
        await wrong.AssertProblemAsync(HttpStatusCode.BadRequest, StudioVoiceCodes.Format);
        await (await agency.Owner.PostAsJsonAsync("/api/studio/voice-notes", new { contentType = "video/mp4", sizeBytes = 10 }))
            .AssertValidationErrorAsync("contentType", ValidationCodes.Unsupported);
        await (await agency.Owner.PostAsJsonAsync("/api/studio/voice-notes", new { contentType = "audio/webm", sizeBytes = 500L * 1024 * 1024 }))
            .AssertValidationErrorAsync("sizeBytes", ValidationCodes.TooLarge);

        var (upload, _) = await UploadAsync(agency, Webm);
        await (await other.Owner.PostAsync($"/api/studio/voice-notes/{upload.Id}/complete", null)).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        await (await other.Owner.DeleteAsync($"/api/studio/voice-notes/{upload.Id}")).AssertProblemAsync(HttpStatusCode.NotFound, ErrorCodes.NotFound);
        Assert.Equal(HttpStatusCode.BadRequest, (await other.Owner.PostAsJsonAsync("/api/studio/drafts", new { voiceNoteId = upload.Id })).StatusCode);

        // A recording that was never confirmed can't be used either.
        var start = await agency.Owner.PostAsJsonAsync("/api/studio/voice-notes", new { contentType = "audio/webm", sizeBytes = 100 });
        var pending = (await start.Content.ReadFromJsonAsync<VoiceNoteUploadResponse>(JsonDefaults.Options))!;
        Assert.Equal(HttpStatusCode.BadRequest, (await agency.Owner.PostAsJsonAsync("/api/studio/drafts", new { voiceNoteId = pending.Id })).StatusCode);
    }
}
