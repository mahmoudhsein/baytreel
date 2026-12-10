using System.Text.Json;
using BaytReel.Core.Audit;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Jobs;
using BaytReel.Core.Products;
using BaytReel.Core.Storage;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Verticals;
using BaytReel.Core.Verticals.RealEstate;
using BaytReel.Core.Web;
using BaytReel.Studio.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BaytReel.Studio.Drafts;

/// <summary>Where agents forward listings: <c>Studio:InboxDomain</c> is the mail domain; unset until inbound email is set up.</summary>
public sealed class StudioInboxOptions
{
    public const string SectionName = "Studio";

    public string? InboxDomain { get; set; }
}

/// <summary>How many drafts wait in each state. Exported arrives with exports.</summary>
public sealed record DraftCounts(int ToReview, int Held, int Approved, int Exported);

/// <param name="InboxAddress">The address agents forward to; null while the agency has none yet.</param>
public sealed record DraftsOverview(string? InboxAddress, DraftCounts Counts, IReadOnlyList<DraftSummary> Items);

/// <summary>One draft in the inbox list.</summary>
public sealed record DraftSummary(Guid Id, string Title, string From, string Status, DateTimeOffset ReceivedAt);

/// <param name="PhotoIds">Photos already uploaded and confirmed (<c>POST /api/studio/photos</c>), in order.</param>
/// <param name="VoiceNoteId">A recording already uploaded and confirmed (<c>POST /api/studio/voice-notes</c>); its words are written down for the draft.</param>
public sealed record CreateDraftRequest(string? Note, List<Guid>? PhotoIds, Guid? VoiceNoteId);

/// <summary>The fields staff edit; anything left out is cleared, so send the whole draft.</summary>
public sealed record UpdateDraftRequest(
    string? Title,
    string? TitleAr,
    string? DealType,
    string? Category,
    string? Location,
    long? PriceAmount,
    Dictionary<string, JsonElement>? Attributes,
    string? DescriptionEn,
    string? DescriptionAr);

/// <param name="Missing">Required facts still empty; approval waits for them.</param>
/// <param name="WriterFailed">The note could not be read automatically; the fields are for staff to fill in.</param>
public sealed record DraftResponse(
    Guid Id,
    string Source,
    string? SenderEmail,
    string Note,
    string Status,
    string? Title,
    string? TitleAr,
    string? DealType,
    string? Category,
    string? Location,
    long? PriceAmount,
    Dictionary<string, JsonElement> Attributes,
    string? DescriptionEn,
    string? DescriptionAr,
    IReadOnlyList<string> Missing,
    bool WriterFailed,
    string? WriterError,
    string? WriterDetail,
    string? Transcript,
    VoiceNoteResponse? VoiceNote,
    IReadOnlyList<PhotoResponse> Photos,
    DateTimeOffset CreatedAt,
    DateTimeOffset? DecidedAt);

public static class StudioErrorCodes
{
    /// <summary>Only a draft waiting for review can be edited, approved or rejected.</summary>
    public const string DraftClosed = "draft_closed";

    /// <summary>A draft still being written can't be deleted yet.</summary>
    public const string DraftWriting = "draft_writing";

    /// <summary>Required facts are empty, so the draft can't be approved yet.</summary>
    public const string DraftIncomplete = "draft_incomplete";
}

/// <summary>
/// Studio's drafts (architecture §6.1): a note becomes a draft listing that staff edit, approve or reject.
/// Everything staff do is audited; nothing is published.
/// </summary>
public static class DraftEndpoints
{
    /// <summary>Facts a listing needs before it can be approved.</summary>
    public static readonly string[] Required = ["deal_type", "category", "location", "price_amount"];

    public static IEndpointRouteBuilder MapDraftEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/studio/drafts").WithTags("Studio").RequireAgency().RequireProduct(Product.Studio);
        group.MapGet("", List).WithName("StudioDrafts");
        group.MapPost("", Create).RequireAgency(MemberRole.Staff).WithName("StudioCreateDraft");
        group.MapGet("/{id:guid}", Get).WithName("StudioDraft");
        group.MapPut("/{id:guid}", Update).RequireAgency(MemberRole.Staff).WithName("StudioUpdateDraft");
        group.MapDelete("/{id:guid}", Remove).RequireAgency(MemberRole.Staff).WithName("StudioRemoveDraft");
        group.MapPost("/{id:guid}/approve", Approve).RequireAgency(MemberRole.Staff).WithName("StudioApproveDraft");
        group.MapPost("/{id:guid}/release", Release).RequireAgency(MemberRole.Staff).WithName("StudioReleaseDraft");
        group.MapPost("/{id:guid}/reject", Reject).RequireAgency(MemberRole.Staff).WithName("StudioRejectDraft");
        return app;
    }

    private static async Task<Ok<DraftsOverview>> List(
        CoreDbContext core, StudioDbContext studio, ITenantContext tenant, IOptions<StudioInboxOptions> options, CancellationToken cancellationToken)
    {
        var domain = options.Value.InboxDomain?.Trim();
        string? address = null;
        if (!string.IsNullOrEmpty(domain))
        {
            var slug = await core.Agencies.AsNoTracking()
                .Where(a => a.Id == tenant.AgencyId).Select(a => a.Slug).SingleOrDefaultAsync(cancellationToken);
            address = slug is null ? null : $"{slug}@{domain}";
        }

        // Rejected drafts leave the inbox; Writing ones are already in it as "to review".
        var drafts = await studio.Drafts.AsNoTracking()
            .Where(d => d.Status != DraftStatus.Rejected)
            .OrderByDescending(d => d.CreatedAt).ThenByDescending(d => d.Id)
            .Take(200)
            .ToListAsync(cancellationToken);
        var counts = await studio.Drafts.AsNoTracking().GroupBy(d => d.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() }).ToListAsync(cancellationToken);
        int Count(params DraftStatus[] statuses) => counts.Where(c => statuses.Contains(c.Status)).Sum(c => c.Count);

        var names = await NamesAsync(core, drafts.Select(d => d.CreatedByUserId), cancellationToken);
        var items = drafts.Select(d => new DraftSummary(
            d.Id, d.Title ?? FirstLine(d.Note), names.GetValueOrDefault(d.CreatedByUserId) ?? d.SenderEmail ?? string.Empty, Wire(d.Status), d.CreatedAt)).ToList();
        return TypedResults.Ok(new DraftsOverview(
            address, new DraftCounts(Count(DraftStatus.ToReview, DraftStatus.Writing), Count(DraftStatus.Held), Count(DraftStatus.Approved), 0), items));
    }

    private static async Task<Results<Ok<DraftResponse>, ValidationProblem>> Create(
        CreateDraftRequest request,
        StudioDbContext studio,
        CoreDbContext core,
        IObjectStorage storage,
        ITenantContext tenant,
        IOptions<StudioPhotoOptions> photoOptions,
        IJobQueue jobs,
        AuditLog audit,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var note = request.Note?.Trim() ?? string.Empty;
        if (note.Length == 0 && request.VoiceNoteId is null)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["note"] = [ValidationCodes.Required] });
        }

        if (note.Length > DraftConfiguration.NoteMaxLength)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["note"] = [ValidationCodes.TooLong] });
        }

        var photoIds = (request.PhotoIds ?? []).Distinct().ToList();
        if (photoIds.Count > photoOptions.Value.MaxPerDraft)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["photoIds"] = [ValidationCodes.TooMany] });
        }

        var photos = await studio.DraftPhotos.Where(p => photoIds.Contains(p.Id)).ToListAsync(cancellationToken);
        if (photos.Count != photoIds.Count || photos.Any(p => p.DraftId is not null || p.Status != PhotoStatus.Ready))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["photoIds"] = [ValidationCodes.NotAllowed] });
        }

        DraftVoiceNote? voice = null;
        if (request.VoiceNoteId is { } voiceId)
        {
            voice = await studio.VoiceNotes.SingleOrDefaultAsync(v => v.Id == voiceId, cancellationToken);
            if (voice is null || voice.DraftId is not null || voice.Status != PhotoStatus.Ready)
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["voiceNoteId"] = [ValidationCodes.NotAllowed] });
            }
        }

        var now = time.GetUtcNow();
        var draft = new Draft
        {
            Id = Guid.CreateVersion7(now),
            Source = "note",
            Note = note,
            Status = DraftStatus.Writing,
            CreatedByUserId = tenant.UserId!.Value,
            CreatedAt = now,
            UpdatedAt = now,
        };
        await using (var transaction = await core.BeginSharedTransactionAsync(studio, cancellationToken))
        {
            studio.Drafts.Add(draft);
            await studio.SaveChangesAsync(cancellationToken);

            // The model has no navigation between the two, so EF can't order the writes: the draft goes in first.
            for (var i = 0; i < photoIds.Count; i++)
            {
                var photo = photos.Single(p => p.Id == photoIds[i]);
                photo.DraftId = draft.Id;
                photo.Position = i;
            }

            if (voice is not null)
            {
                voice.DraftId = draft.Id;
            }

            await studio.SaveChangesAsync(cancellationToken);
            audit.Record(core, "studio.draft_created", "draft", draft.Id.ToString(), after: new { draft.Id, draft.Source, Photos = photoIds.Count, Voice = voice is not null });
            await core.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        // After the commit, so the job always finds the draft.
        await jobs.EnqueueAsync(
            new WriteDraft(draft.Id),
            new EnqueueOptions { IdempotencyKey = $"studio-write:{draft.Id:N}", Priority = JobPriority.Interactive },
            cancellationToken);
        return TypedResults.Ok(await ResponseAsync(draft, studio, storage, cancellationToken));
    }

    private static async Task<Results<Ok<DraftResponse>, ProblemHttpResult>> Get(Guid id, StudioDbContext studio, IObjectStorage storage, CancellationToken cancellationToken)
    {
        var draft = await studio.Drafts.AsNoTracking().SingleOrDefaultAsync(d => d.Id == id, cancellationToken);
        return draft is null ? Problems.NotFound() : TypedResults.Ok(await ResponseAsync(draft, studio, storage, cancellationToken));
    }

    private static async Task<Results<Ok<DraftResponse>, ValidationProblem, ProblemHttpResult>> Update(
        Guid id,
        UpdateDraftRequest request,
        StudioDbContext studio,
        CoreDbContext core,
        IObjectStorage storage,
        VerticalRegistry verticals,
        AuditLog audit,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var draft = await studio.Drafts.SingleOrDefaultAsync(d => d.Id == id, cancellationToken);
        if (draft is null)
        {
            return Problems.NotFound();
        }

        // Staff can keep correcting a draft after approving it; it stays approved as long as the required facts stay filled.
        if (draft.Status is not (DraftStatus.ToReview or DraftStatus.Approved))
        {
            return Closed();
        }

        var vertical = verticals.Get(RealEstateVertical.VerticalId);
        var errors = new Dictionary<string, string[]>();
        var attributes = vertical.Validate(request.Attributes ?? new Dictionary<string, JsonElement>());
        if (attributes.Problems.Count > 0)
        {
            errors["attributes"] = [ValidationCodes.Unsupported];
        }

        if (request.DealType is { Length: > 0 } deal && !vertical.DealTypes.Contains(deal))
        {
            errors["dealType"] = [ValidationCodes.Unsupported];
        }

        if (request.PriceAmount is <= 0)
        {
            errors["priceAmount"] = [ValidationCodes.OutOfRange];
        }

        CheckLength(errors, "title", request.Title, 200);
        CheckLength(errors, "titleAr", request.TitleAr, 200);
        CheckLength(errors, "category", request.Category, 60);
        CheckLength(errors, "location", request.Location, 200);
        CheckLength(errors, "descriptionEn", request.DescriptionEn, 4000);
        CheckLength(errors, "descriptionAr", request.DescriptionAr, 4000);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var before = Snapshot(draft);
        draft.Title = Blank(request.Title);
        draft.TitleAr = Blank(request.TitleAr);
        draft.DealType = Blank(request.DealType);
        draft.Category = Blank(request.Category);
        draft.Location = Blank(request.Location);
        draft.PriceAmount = request.PriceAmount;
        draft.AttributesJson = JsonSerializer.Serialize(attributes.Valid, JsonDefaults.Options);
        draft.DescriptionEn = Blank(request.DescriptionEn);
        draft.DescriptionAr = Blank(request.DescriptionAr);
        if (draft.Status == DraftStatus.Approved && MissingFacts(draft).Count > 0)
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, StudioErrorCodes.DraftIncomplete, "An approved listing keeps its required facts.");
        }

        draft.UpdatedAt = time.GetUtcNow();
        await SaveAsync(studio, core, audit, "studio.draft_edited", draft, before, Snapshot(draft), cancellationToken);
        return TypedResults.Ok(await ResponseAsync(draft, studio, storage, cancellationToken));
    }

    private static async Task<Results<Ok<DraftResponse>, ProblemHttpResult>> Approve(
        Guid id, StudioDbContext studio, CoreDbContext core, IObjectStorage storage, ITenantContext tenant, AuditLog audit, TimeProvider time, CancellationToken cancellationToken)
    {
        var draft = await studio.Drafts.SingleOrDefaultAsync(d => d.Id == id, cancellationToken);
        if (draft is null)
        {
            return Problems.NotFound();
        }

        if (draft.Status != DraftStatus.ToReview)
        {
            return Closed();
        }

        if (MissingFacts(draft).Count > 0)
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, StudioErrorCodes.DraftIncomplete, "Fill in the missing facts before approving.");
        }

        return await DecideAsync(draft, DraftStatus.Approved, "studio.draft_approved", studio, core, storage, tenant, audit, time, cancellationToken);
    }

    /// <summary>Staff accept a held email: it is written like any other note.</summary>
    private static async Task<Results<Ok<DraftResponse>, ProblemHttpResult>> Release(
        Guid id, StudioDbContext studio, CoreDbContext core, IObjectStorage storage, IJobQueue jobs, ITenantContext tenant, AuditLog audit, TimeProvider time,
        CancellationToken cancellationToken)
    {
        var draft = await studio.Drafts.SingleOrDefaultAsync(d => d.Id == id, cancellationToken);
        if (draft is null)
        {
            return Problems.NotFound();
        }

        if (draft.Status != DraftStatus.Held)
        {
            return Closed();
        }

        var before = Snapshot(draft);
        draft.Status = DraftStatus.Writing;
        draft.UpdatedAt = time.GetUtcNow();
        await SaveAsync(studio, core, audit, "studio.draft_released", draft, before, Snapshot(draft), cancellationToken);
        await jobs.EnqueueAsync(
            new WriteDraft(draft.Id),
            new EnqueueOptions { IdempotencyKey = $"studio-write:{draft.Id:N}", Priority = JobPriority.Interactive },
            cancellationToken);
        return TypedResults.Ok(await ResponseAsync(draft, studio, storage, cancellationToken));
    }

    /// <summary>
    /// Deletes a draft with its photos, voice note and posts (the database cascades), then their files. A draft that is
    /// still being written waits for the writer to finish first.
    /// </summary>
    private static async Task<Results<NoContent, ProblemHttpResult>> Remove(
        Guid id, StudioDbContext studio, CoreDbContext core, IObjectStorage storage, AuditLog audit, CancellationToken cancellationToken)
    {
        var draft = await studio.Drafts.SingleOrDefaultAsync(d => d.Id == id, cancellationToken);
        if (draft is null)
        {
            return Problems.NotFound();
        }

        if (draft.Status == DraftStatus.Writing)
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, StudioErrorCodes.DraftWriting, "The draft is still being written.");
        }

        var keys = (await studio.DraftPhotos.AsNoTracking().Where(p => p.DraftId == id).Select(p => p.StorageKey).ToListAsync(cancellationToken))
            .Concat(await studio.VoiceNotes.AsNoTracking().Where(v => v.DraftId == id).Select(v => v.StorageKey).ToListAsync(cancellationToken))
            .ToList();
        await using var transaction = await core.BeginSharedTransactionAsync(studio, cancellationToken);
        studio.Drafts.Remove(draft);
        await studio.SaveChangesAsync(cancellationToken);
        audit.Record(core, "studio.draft_deleted", "draft", draft.Id.ToString(), before: new { draft.Id, draft.Title, Status = draft.Status.ToString() });
        await core.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        if (keys.Count > 0)
        {
            await storage.DeleteAsync(keys, cancellationToken);
        }

        return TypedResults.NoContent();
    }

    private static async Task<Results<Ok<DraftResponse>, ProblemHttpResult>> Reject(
        Guid id, StudioDbContext studio, CoreDbContext core, IObjectStorage storage, ITenantContext tenant, AuditLog audit, TimeProvider time, CancellationToken cancellationToken)
    {
        var draft = await studio.Drafts.SingleOrDefaultAsync(d => d.Id == id, cancellationToken);
        if (draft is null)
        {
            return Problems.NotFound();
        }

        if (draft.Status is not (DraftStatus.ToReview or DraftStatus.Held))
        {
            return Closed();
        }

        return await DecideAsync(draft, DraftStatus.Rejected, "studio.draft_rejected", studio, core, storage, tenant, audit, time, cancellationToken);
    }

    private static async Task<Results<Ok<DraftResponse>, ProblemHttpResult>> DecideAsync(
        Draft draft, DraftStatus status, string action, StudioDbContext studio, CoreDbContext core, IObjectStorage storage, ITenantContext tenant,
        AuditLog audit, TimeProvider time, CancellationToken cancellationToken)
    {
        var before = Snapshot(draft);
        draft.Status = status;
        draft.DecidedByUserId = tenant.UserId;
        draft.DecidedAt = time.GetUtcNow();
        draft.UpdatedAt = draft.DecidedAt.Value;
        await SaveAsync(studio, core, audit, action, draft, before, Snapshot(draft), cancellationToken);
        return TypedResults.Ok(await ResponseAsync(draft, studio, storage, cancellationToken));
    }

    private static async Task SaveAsync(
        StudioDbContext studio, CoreDbContext core, AuditLog audit, string action, Draft draft, object before, object after, CancellationToken cancellationToken)
    {
        await using var transaction = await core.BeginSharedTransactionAsync(studio, cancellationToken);
        await studio.SaveChangesAsync(cancellationToken);
        audit.Record(core, action, "draft", draft.Id.ToString(), before: before, after: after);
        await core.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static ProblemHttpResult Closed() =>
        Problems.WithCode(StatusCodes.Status409Conflict, StudioErrorCodes.DraftClosed, "This draft was already decided.");

    private static void CheckLength(Dictionary<string, string[]> errors, string field, string? value, int max)
    {
        if (value is not null && value.Trim().Length > max)
        {
            errors[field] = [ValidationCodes.TooLong];
        }
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string FirstLine(string note)
    {
        var line = note.Split('\n', 2)[0].Trim();
        return line.Length > 80 ? line[..80] : line;
    }

    private static string Wire(DraftStatus status) => status switch
    {
        DraftStatus.Approved => "approved",
        DraftStatus.Held => "held",
        _ => "to_review",
    };

    private static object Snapshot(Draft d) => new
    {
        d.Title, d.TitleAr, d.DealType, d.Category, d.Location, d.PriceAmount, Attributes = d.AttributesJson, d.DescriptionEn, d.DescriptionAr, Status = d.Status.ToString(),
    };

    private static List<string> MissingFacts(Draft d)
    {
        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(d.DealType))
        {
            missing.Add("deal_type");
        }

        if (string.IsNullOrWhiteSpace(d.Category))
        {
            missing.Add("category");
        }

        if (string.IsNullOrWhiteSpace(d.Location))
        {
            missing.Add("location");
        }

        if (d.PriceAmount is null)
        {
            missing.Add("price_amount");
        }

        return missing;
    }

    private static async Task<DraftResponse> ResponseAsync(Draft d, StudioDbContext studio, IObjectStorage storage, CancellationToken cancellationToken)
    {
        var photos = await studio.DraftPhotos.AsNoTracking().Where(p => p.DraftId == d.Id).OrderBy(p => p.Position).ThenBy(p => p.Id).ToListAsync(cancellationToken);
        var voice = await studio.VoiceNotes.AsNoTracking().SingleOrDefaultAsync(v => v.DraftId == d.Id, cancellationToken);
        return new DraftResponse(
            d.Id, d.Source, d.SenderEmail, d.Note, d.Status switch { DraftStatus.Writing => "writing", DraftStatus.Approved => "approved", DraftStatus.Rejected => "rejected", DraftStatus.Held => "held", _ => "to_review" },
            d.Title, d.TitleAr, d.DealType, d.Category, d.Location, d.PriceAmount,
            JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(d.AttributesJson, JsonDefaults.Options) ?? [],
            d.DescriptionEn, d.DescriptionAr, MissingFacts(d), d.WriterError is not null, d.WriterError, d.WriterDetail, voice?.Transcript,
            voice is null ? null : new VoiceNoteResponse(voice.Id, storage.PresignGet(voice.StorageKey)),
            photos.Select(p => new PhotoResponse(p.Id, PhotoEndpoints.Wire(p.Status), storage.PresignGet(p.StorageKey))).ToList(),
            d.CreatedAt, d.DecidedAt);
    }

    private static async Task<Dictionary<Guid, string?>> NamesAsync(CoreDbContext core, IEnumerable<Guid> userIds, CancellationToken cancellationToken)
    {
        var ids = userIds.Distinct().ToList();
        // Members of the current agency only (RLS on memberships); never phone numbers.
        return await (from m in core.Memberships.AsNoTracking()
                      join u in core.Users.AsNoTracking() on m.UserId equals u.Id
                      where ids.Contains(u.Id)
                      select new { u.Id, Name = m.DisplayName ?? u.Name })
            .ToDictionaryAsync(u => u.Id, u => (string?)u.Name, cancellationToken);
    }
}
