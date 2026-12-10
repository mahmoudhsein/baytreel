using System.Text.Json;
using BaytReel.Core.Ai;
using BaytReel.Core.Common;
using BaytReel.Core.Jobs;
using BaytReel.Core.Speech;
using BaytReel.Core.Storage;
using BaytReel.Core.Verticals;
using BaytReel.Core.Verticals.RealEstate;
using BaytReel.Studio.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BaytReel.Studio.Drafts;

public sealed record WriteDraft(Guid DraftId);

/// <summary>
/// Writes the listing fields and descriptions from a draft's note (job <c>studio.write_listing</c>). What the
/// vertical's rules reject is dropped; when the writer can't answer the draft still opens for staff to fill in.
/// </summary>
public sealed class WriteDraftHandler(
    StudioDbContext studio, IAiService ai, ISpeechTranscriber speech, IObjectStorage storage, VerticalRegistry verticals, TimeProvider time,
    ILogger<WriteDraftHandler> logger)
    : IJobHandler<WriteDraft>
{
    public const string JobType = "studio.write_draft";

    public async Task HandleAsync(WriteDraft payload, JobContext context, CancellationToken cancellationToken)
    {
        var draft = await studio.Drafts.SingleOrDefaultAsync(d => d.Id == payload.DraftId, cancellationToken)
            ?? throw new PermanentJobFailureException("The draft doesn't exist.");
        if (draft.Status != DraftStatus.Writing)
        {
            return;
        }

        var voice = await studio.VoiceNotes.SingleOrDefaultAsync(v => v.DraftId == draft.Id, cancellationToken);
        if (voice is { Transcript: null })
        {
            try
            {
                voice.Transcript = await TranscribeAsync(voice, cancellationToken);
                await studio.SaveChangesAsync(cancellationToken);
            }
            catch (SpeechUnavailableException e) when (e.Transient && context.Attempt < context.MaxAttempts)
            {
                // The speech service was busy: let the queue try again later.
                throw;
            }
            catch (SpeechUnavailableException e)
            {
                draft.WriterError = "speech_" + e.Code;
            }
        }

        var data = new List<AiData>();
        if (draft.Note.Length > 0)
        {
            data.Add(new AiData("note", draft.Note));
        }

        if (voice?.Transcript is { } transcript && !string.IsNullOrWhiteSpace(transcript))
        {
            data.Add(new AiData("voice_note_transcript", transcript));
        }

        if (data.Count == 0)
        {
            // Nothing to read (a recording that couldn't be turned into text, or silence): staff fill the draft in.
            draft.WriterError ??= "no_text";
        }
        else
        {
            var vertical = verticals.Get(RealEstateVertical.VerticalId);
            try
            {
                var result = await ai.RunAsync(
                    DraftWriterTask.For(vertical),
                    new AiRequest
                    {
                        Task = "Read the note and the voice note transcript (whichever are given) and fill in the draft listing.",
                        Data = data,
                        Related = new AiRelated("draft", draft.Id.ToString()),
                    },
                    cancellationToken);
                Apply(draft, result.Output, vertical);
            }
            catch (AiBudgetExceededException)
            {
                draft.WriterError = "budget_exceeded";
                logger.LogWarning("Draft {DraftId} was not written: the agency's AI budget is used up", draft.Id);
            }
            catch (AiUnavailableException e)
            {
                draft.WriterError = e.Code;
                draft.WriterDetail = e.Detail is { Length: > 500 } detail ? detail[..500] : e.Detail;
                logger.LogWarning(e, "Draft {DraftId} was not written: the model call failed with {Code}", draft.Id, e.Code);
            }
            catch (Exception e) when (e is not OperationCanceledException && context.Attempt >= context.MaxAttempts)
            {
                // Out of retries: open the draft for staff rather than leave it "writing" for good.
                draft.WriterError = "unexpected";
                logger.LogError(e, "Draft {DraftId} was not written: unexpected failure on the last attempt", draft.Id);
            }
        }

        draft.Status = DraftStatus.ToReview;
        draft.UpdatedAt = time.GetUtcNow();
        await studio.SaveChangesAsync(cancellationToken);
    }

    private async Task<string> TranscribeAsync(DraftVoiceNote voice, CancellationToken cancellationToken)
    {
        await using var audio = await storage.OpenReadAsync(voice.StorageKey, cancellationToken)
            ?? throw new SpeechUnavailableException("rejected", false, "The recording is gone.");
        var text = (await speech.TranscribeAsync(audio, voice.ContentType, cancellationToken)).Trim();
        return text.Length > DraftVoiceNoteConfiguration.TranscriptMaxLength ? text[..DraftVoiceNoteConfiguration.TranscriptMaxLength] : text;
    }

    /// <summary>Copies the answer into the draft, keeping only values the vertical accepts.</summary>
    internal static void Apply(Draft draft, DraftWriterAnswer answer, VerticalDefinition vertical)
    {
        draft.Title = Clean(answer.Title, 200);
        draft.TitleAr = Clean(answer.TitleAr, 200);
        draft.DealType = answer.DealType is { } deal && vertical.DealTypes.Contains(deal) ? deal : null;
        draft.Category = Clean(answer.Category, 60);
        draft.Location = Clean(answer.Location, 200);
        draft.PriceAmount = answer.PriceAmount is > 0 ? answer.PriceAmount : null;
        draft.DescriptionEn = Clean(answer.DescriptionEn, 4000);
        draft.DescriptionAr = Clean(answer.DescriptionAr, 4000);

        var input = new Dictionary<string, JsonElement>();
        foreach (var attribute in answer.Attributes)
        {
            input[attribute.Name] = JsonSerializer.SerializeToElement(attribute.Value.Trim());
        }

        draft.AttributesJson = JsonSerializer.Serialize(vertical.Validate(input).Valid, JsonDefaults.Options);
    }

    private static string? Clean(string? value, int max)
    {
        var text = value?.Trim();
        return string.IsNullOrEmpty(text) ? null : text.Length > max ? text[..max] : text;
    }
}
