using BaytReel.Core.Common;
using BaytReel.Core.Products;
using BaytReel.Core.Storage;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Web;
using BaytReel.Studio.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BaytReel.Studio.Drafts;

public sealed class StudioVoiceOptions
{
    public const string SectionName = "Studio:Voice";

    public long MaxBytes { get; set; } = 25 * 1024 * 1024;
}

public sealed record StartVoiceNoteRequest(string? ContentType, long? SizeBytes);

public sealed record VoiceNoteUploadResponse(Guid Id, string UploadUrl, string ContentType);

/// <param name="Url">A short-lived link to the recording, for playing it back.</param>
public sealed record VoiceNoteResponse(Guid Id, string Url);

public static class StudioVoiceCodes
{
    public const string NotUploaded = "voice_not_uploaded";
    public const string TooLarge = "voice_too_large";
    public const string Format = "voice_format";
}

/// <summary>Voice notes for drafts (architecture §6.1): uploaded straight to storage, checked by content and size, transcribed by the draft's job.</summary>
public static class VoiceNoteEndpoints
{
    private static readonly HashSet<string> Types = ["audio/webm", "audio/ogg", "audio/wav", "audio/mpeg", "audio/mp4"];

    public static IEndpointRouteBuilder MapVoiceNoteEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/studio/voice-notes").WithTags("Studio").RequireAgency(MemberRole.Staff).RequireProduct(Product.Studio);
        group.MapPost("", Start).WithName("StudioStartVoiceNote");
        group.MapPost("/{id:guid}/complete", Complete).WithName("StudioCompleteVoiceNote");
        group.MapDelete("/{id:guid}", Remove).WithName("StudioRemoveVoiceNote");
        return app;
    }

    private static async Task<Results<Ok<VoiceNoteUploadResponse>, ValidationProblem>> Start(
        StartVoiceNoteRequest request, StudioDbContext studio, IObjectStorage storage, ITenantContext tenant,
        IOptions<StudioVoiceOptions> options, TimeProvider time, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        var type = request.ContentType?.Trim().ToLowerInvariant();
        if (type is null || !Types.Contains(type))
        {
            errors["contentType"] = [ValidationCodes.Unsupported];
        }

        if (request.SizeBytes is null or <= 0)
        {
            errors["sizeBytes"] = [ValidationCodes.Required];
        }
        else if (request.SizeBytes > options.Value.MaxBytes)
        {
            errors["sizeBytes"] = [ValidationCodes.TooLarge];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var now = time.GetUtcNow();
        var id = Guid.CreateVersion7(now);
        var key = StorageKeys.For(tenant.AgencyId!.Value, "studio", "voice", $"{id:N}.{Extension(type!)}");
        studio.VoiceNotes.Add(new DraftVoiceNote
        {
            Id = id,
            StorageKey = key,
            ContentType = type!,
            SizeBytes = request.SizeBytes!.Value,
            Status = PhotoStatus.Uploading,
            CreatedByUserId = tenant.UserId!.Value,
            CreatedAt = now,
        });
        await studio.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(new VoiceNoteUploadResponse(id, storage.PresignPut(key, type!), type!));
    }

    private static async Task<Results<Ok<VoiceNoteResponse>, ProblemHttpResult>> Complete(
        Guid id, StudioDbContext studio, IObjectStorage storage, IOptions<StudioVoiceOptions> options, CancellationToken cancellationToken)
    {
        var voice = await studio.VoiceNotes.SingleOrDefaultAsync(v => v.Id == id, cancellationToken);
        if (voice is null)
        {
            return Problems.NotFound();
        }

        if (voice.Status == PhotoStatus.Ready)
        {
            return TypedResults.Ok(new VoiceNoteResponse(voice.Id, storage.PresignGet(voice.StorageKey)));
        }

        var size = await storage.GetSizeAsync(voice.StorageKey, cancellationToken);
        if (size is null)
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, StudioVoiceCodes.NotUploaded, "The recording hasn't reached storage.");
        }

        if (size > options.Value.MaxBytes)
        {
            return await DiscardAsync(voice, studio, storage, StudioVoiceCodes.TooLarge, "The recording is too large.", cancellationToken);
        }

        var header = new byte[12];
        var read = 0;
        await using (var stream = await storage.OpenReadAsync(voice.StorageKey, cancellationToken))
        {
            while (stream is not null && read < header.Length)
            {
                var n = await stream.ReadAsync(header.AsMemory(read), cancellationToken);
                if (n == 0)
                {
                    break;
                }

                read += n;
            }
        }

        if (!MatchesType(header.AsSpan(0, read), voice.ContentType))
        {
            return await DiscardAsync(voice, studio, storage, StudioVoiceCodes.Format, "The file isn't a supported recording.", cancellationToken);
        }

        voice.SizeBytes = size.Value;
        voice.Status = PhotoStatus.Ready;
        await studio.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(new VoiceNoteResponse(voice.Id, storage.PresignGet(voice.StorageKey)));
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> Remove(
        Guid id, StudioDbContext studio, IObjectStorage storage, CancellationToken cancellationToken)
    {
        var voice = await studio.VoiceNotes.SingleOrDefaultAsync(v => v.Id == id, cancellationToken);
        if (voice is null)
        {
            return Problems.NotFound();
        }

        if (voice.DraftId is not null)
        {
            // Its text is already part of the draft; removing the recording afterwards would only hide where it came from.
            return Problems.WithCode(StatusCodes.Status409Conflict, StudioErrorCodes.DraftClosed, "This recording belongs to a draft.");
        }

        studio.VoiceNotes.Remove(voice);
        await studio.SaveChangesAsync(cancellationToken);
        await storage.DeleteAsync([voice.StorageKey], cancellationToken);
        return TypedResults.NoContent();
    }

    private static async Task<ProblemHttpResult> DiscardAsync(
        DraftVoiceNote voice, StudioDbContext studio, IObjectStorage storage, string code, string title, CancellationToken cancellationToken)
    {
        await storage.DeleteAsync([voice.StorageKey], cancellationToken);
        studio.VoiceNotes.Remove(voice);
        await studio.SaveChangesAsync(cancellationToken);
        return Problems.WithCode(StatusCodes.Status400BadRequest, code, title);
    }

    private static string Extension(string contentType) => contentType switch
    {
        "audio/webm" => "webm",
        "audio/ogg" => "ogg",
        "audio/wav" => "wav",
        "audio/mpeg" => "mp3",
        _ => "m4a",
    };

    /// <summary>The file's own first bytes must match the type it claims.</summary>
    internal static bool MatchesType(ReadOnlySpan<byte> header, string contentType) => contentType switch
    {
        "audio/webm" => header.Length >= 4 && header[0] == 0x1A && header[1] == 0x45 && header[2] == 0xDF && header[3] == 0xA3,
        "audio/ogg" => header.Length >= 4 && header[..4].SequenceEqual("OggS"u8),
        "audio/wav" => header.Length >= 12 && header[..4].SequenceEqual("RIFF"u8) && header[8..12].SequenceEqual("WAVE"u8),
        "audio/mpeg" => header.Length >= 3 && ((header[0] == 0x49 && header[1] == 0x44 && header[2] == 0x33) || (header[0] == 0xFF && (header[1] & 0xE0) == 0xE0)),
        "audio/mp4" => header.Length >= 8 && header[4..8].SequenceEqual("ftyp"u8),
        _ => false,
    };
}
