using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using BaytReel.Core.Audit;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Jobs;
using BaytReel.Core.Storage;
using BaytReel.Core.Tenancy;
using BaytReel.Studio.Data;
using BaytReel.Studio.Drafts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BaytReel.Studio.Inbound;

/// <summary>
/// Turns a stored inbound mail into a draft (job <c>studio.process_email</c>): its text becomes the note, pictures
/// become photos and the first recording becomes the voice note, each checked by content and size. A mail from
/// someone who isn't on the agency's team becomes a held draft that staff release or discard; a draft is never
/// published without a person.
/// </summary>
public sealed partial class ProcessInboundEmailHandler(
    StudioDbContext studio,
    CoreDbContext core,
    IObjectStorage storage,
    IJobQueue jobs,
    ITenantContext tenant,
    AuditLog audit,
    IOptions<StudioPhotoOptions> photoOptions,
    IOptions<StudioVoiceOptions> voiceOptions,
    TimeProvider time) : IJobHandler<ProcessInboundEmail>
{
    public const string JobType = "studio.process_email";

    /// <summary>Smaller pictures are signature logos and tracking pixels, not listing photos.</summary>
    private const int MinPhotoBytes = 8 * 1024;

    public async Task HandleAsync(ProcessInboundEmail payload, JobContext context, CancellationToken cancellationToken)
    {
        var agencyId = tenant.AgencyId ?? throw new PermanentJobFailureException("The mail has no agency.");
        var draftId = new Guid(Convert.FromHexString(payload.Hash)[..16]);
        if (await studio.Drafts.AnyAsync(d => d.Id == draftId, cancellationToken))
        {
            return;
        }

        await using var stream = await storage.OpenReadAsync(payload.StorageKey, cancellationToken)
            ?? throw new PermanentJobFailureException("The stored mail is gone.");
        using var mail = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var root = mail.RootElement;

        var note = Note(root);
        var now = time.GetUtcNow();
        var photos = new List<DraftPhoto>();
        DraftVoiceNote? voice = null;
        if (root.TryGetProperty("Attachments", out var attachments) && attachments.ValueKind == JsonValueKind.Array)
        {
            foreach (var attachment in attachments.EnumerateArray())
            {
                if (InboundEmailEndpoints.Text(attachment, "Content") is not { } base64 || !TryDecode(base64, out var bytes))
                {
                    continue;
                }

                var header = bytes.AsSpan(0, Math.Min(bytes.Length, 12));
                if (bytes.Length >= MinPhotoBytes && bytes.Length <= photoOptions.Value.MaxBytes && photos.Count < photoOptions.Value.MaxPerDraft
                    && PhotoType(header) is { } photoType)
                {
                    var id = Guid.CreateVersion7(now);
                    var key = StorageKeys.For(agencyId, "studio", "photos", $"{id:N}.{photoType.Extension}");
                    await storage.PutAsync(key, new MemoryStream(bytes), photoType.ContentType, cancellationToken);
                    photos.Add(new DraftPhoto
                    {
                        Id = id, StorageKey = key, ContentType = photoType.ContentType, SizeBytes = bytes.Length, Status = PhotoStatus.Ready,
                        Position = photos.Count, CreatedByUserId = payload.SenderUserId ?? Guid.Empty, CreatedAt = now,
                    });
                }
                else if (voice is null && bytes.Length <= voiceOptions.Value.MaxBytes && VoiceType(header) is { } voiceType)
                {
                    var id = Guid.CreateVersion7(now);
                    var key = StorageKeys.For(agencyId, "studio", "voice", $"{id:N}.{voiceType.Extension}");
                    await storage.PutAsync(key, new MemoryStream(bytes), voiceType.ContentType, cancellationToken);
                    voice = new DraftVoiceNote
                    {
                        Id = id, StorageKey = key, ContentType = voiceType.ContentType, SizeBytes = bytes.Length, Status = PhotoStatus.Ready,
                        CreatedByUserId = payload.SenderUserId ?? Guid.Empty, CreatedAt = now,
                    };
                }
            }
        }

        if (note.Length == 0 && photos.Count == 0 && voice is null)
        {
            // Nothing a draft could be written from (an empty mail, or attachments we don't read).
            return;
        }

        var held = payload.SenderUserId is null;
        var from = InboundEmailEndpoints.Text(root.TryGetProperty("FromFull", out var fromFull) ? fromFull : default, "Email") ?? InboundEmailEndpoints.Text(root, "From");
        var draft = new Draft
        {
            Id = draftId,
            Source = "email",
            Note = note,
            SenderEmail = EmailAddress.TryNormalize(from, out var sender) ? sender : null,
            Status = held ? DraftStatus.Held : DraftStatus.Writing,
            CreatedByUserId = payload.SenderUserId ?? Guid.Empty,
            CreatedAt = now,
            UpdatedAt = now,
        };
        await using (var transaction = await core.BeginSharedTransactionAsync(studio, cancellationToken))
        {
            studio.Drafts.Add(draft);
            await studio.SaveChangesAsync(cancellationToken);

            // No navigation between the tables, so EF can't order the writes: the draft goes in first.
            foreach (var photo in photos)
            {
                photo.DraftId = draft.Id;
                studio.DraftPhotos.Add(photo);
            }

            if (voice is not null)
            {
                voice.DraftId = draft.Id;
                studio.VoiceNotes.Add(voice);
            }

            await studio.SaveChangesAsync(cancellationToken);
            audit.Record(core, "studio.draft_created", "draft", draft.Id.ToString(),
                after: new { draft.Id, draft.Source, Held = held, Photos = photos.Count, Voice = voice is not null });
            await core.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        if (!held)
        {
            await jobs.EnqueueAsync(
                new WriteDraft(draft.Id),
                new EnqueueOptions { IdempotencyKey = $"studio-write:{draft.Id:N}", Priority = JobPriority.Interactive },
                cancellationToken);
        }
    }

    /// <summary>The subject and the plain-text body (the HTML one with its tags removed when there is none), cut to the note's limit.</summary>
    internal static string Note(JsonElement mail)
    {
        var subject = InboundEmailEndpoints.Text(mail, "Subject")?.Trim() ?? string.Empty;
        var body = InboundEmailEndpoints.Text(mail, "TextBody")?.Trim();
        if (string.IsNullOrWhiteSpace(body) && InboundEmailEndpoints.Text(mail, "HtmlBody") is { } html)
        {
            body = WebUtility.HtmlDecode(Tags().Replace(Breaks().Replace(Hidden().Replace(html, " "), "\n"), string.Empty));
            body = Blanks().Replace(body, "\n\n").Trim();
        }

        var text = string.Join("\n\n", new[] { subject.Length > 0 ? $"Subject: {subject}" : null, body }.Where(s => !string.IsNullOrWhiteSpace(s)));
        return text.Length > DraftConfiguration.NoteMaxLength ? text[..DraftConfiguration.NoteMaxLength] : text;
    }

    private static bool TryDecode(string base64, out byte[] bytes)
    {
        try
        {
            bytes = Convert.FromBase64String(base64);
            return bytes.Length > 0;
        }
        catch (FormatException)
        {
            bytes = [];
            return false;
        }
    }

    // The file's own first bytes decide what it is; the name and declared type in the mail are not trusted.
    private static (string ContentType, string Extension)? PhotoType(ReadOnlySpan<byte> header)
    {
        foreach (var (type, extension) in new[] { ("image/jpeg", "jpg"), ("image/png", "png"), ("image/webp", "webp") })
        {
            if (PhotoEndpoints.MatchesType(header, type))
            {
                return (type, extension);
            }
        }

        return null;
    }

    private static (string ContentType, string Extension)? VoiceType(ReadOnlySpan<byte> header)
    {
        foreach (var (type, extension) in new[] { ("audio/webm", "webm"), ("audio/ogg", "ogg"), ("audio/wav", "wav"), ("audio/mpeg", "mp3"), ("audio/mp4", "m4a") })
        {
            if (VoiceNoteEndpoints.MatchesType(header, type))
            {
                return (type, extension);
            }
        }

        return null;
    }

    [GeneratedRegex(@"<(style|script|head)\b.*?</\1>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Hidden();

    [GeneratedRegex(@"<(br|/p|/div|/li|/tr)\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex Breaks();

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"[ \t]*\n(\s*\n)+")]
    private static partial Regex Blanks();
}
