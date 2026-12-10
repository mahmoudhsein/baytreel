using BaytReel.Core.Audit;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Jobs;
using BaytReel.Core.Products;
using BaytReel.Core.Security;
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

public sealed class StudioPhotoOptions
{
    public const string SectionName = "Studio:Photos";

    public long MaxBytes { get; set; } = 10 * 1024 * 1024;

    public int MaxPerDraft { get; set; } = 12;
}

public sealed record StartPhotoRequest(string? ContentType, long? SizeBytes);

/// <summary>Where the browser PUTs the file (straight to storage; the API never handles the bytes).</summary>
public sealed record PhotoUploadResponse(Guid Id, string UploadUrl, string ContentType);

/// <param name="Status">"scanning" (not shown yet), "ready" or "rejected".</param>
/// <param name="Url">A short-lived link to the picture; only for a ready photo.</param>
public sealed record PhotoResponse(Guid Id, string Status, string? Url);

public static class StudioPhotoCodes
{
    public const string NotUploaded = "photo_not_uploaded";
    public const string TooLarge = "photo_too_large";
    public const string Format = "photo_format";
}

public sealed record ScanDraftPhoto(Guid PhotoId);

/// <summary>Photos for drafts (architecture §6.1): checked by content and size, scanned, shown only when clean.</summary>
public static class PhotoEndpoints
{
    private static readonly Dictionary<string, string> Extensions = new()
    {
        ["image/jpeg"] = "jpg",
        ["image/png"] = "png",
        ["image/webp"] = "webp",
    };

    public static IEndpointRouteBuilder MapPhotoEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/studio/photos").WithTags("Studio").RequireAgency(MemberRole.Staff).RequireProduct(Product.Studio);
        group.MapPost("", Start).WithName("StudioStartPhoto");
        group.MapPost("/{id:guid}/complete", Complete).WithName("StudioCompletePhoto");
        group.MapDelete("/{id:guid}", Remove).WithName("StudioRemovePhoto");
        return app;
    }

    private static async Task<Results<Ok<PhotoUploadResponse>, ValidationProblem>> Start(
        StartPhotoRequest request, StudioDbContext studio, IObjectStorage storage, ITenantContext tenant,
        IOptions<StudioPhotoOptions> options, TimeProvider time, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        var type = request.ContentType?.Trim().ToLowerInvariant();
        if (type is null || !Extensions.ContainsKey(type))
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
        var key = StorageKeys.For(tenant.AgencyId!.Value, "studio", "photos", $"{id:N}.{Extensions[type!]}");
        studio.DraftPhotos.Add(new DraftPhoto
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
        return TypedResults.Ok(new PhotoUploadResponse(id, storage.PresignPut(key, type!), type!));
    }

    /// <summary>Checks what reached storage (size, then the file's own first bytes), then queues the scan.</summary>
    private static async Task<Results<Ok<PhotoResponse>, ProblemHttpResult>> Complete(
        Guid id, StudioDbContext studio, IObjectStorage storage, IJobQueue jobs, IOptions<StudioPhotoOptions> options, CancellationToken cancellationToken)
    {
        var photo = await studio.DraftPhotos.SingleOrDefaultAsync(p => p.Id == id, cancellationToken);
        if (photo is null)
        {
            return Problems.NotFound();
        }

        if (photo.Status != PhotoStatus.Uploading)
        {
            return TypedResults.Ok(new PhotoResponse(photo.Id, Wire(photo.Status), null));
        }

        var size = await storage.GetSizeAsync(photo.StorageKey, cancellationToken);
        if (size is null)
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, StudioPhotoCodes.NotUploaded, "The photo hasn't reached storage.");
        }

        if (size > options.Value.MaxBytes)
        {
            return await DiscardAsync(photo, studio, storage, StatusCodes.Status400BadRequest, StudioPhotoCodes.TooLarge, "The photo is too large.", cancellationToken);
        }

        var header = new byte[12];
        var read = 0;
        await using (var stream = await storage.OpenReadAsync(photo.StorageKey, cancellationToken))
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

        if (!MatchesType(header.AsSpan(0, read), photo.ContentType))
        {
            return await DiscardAsync(photo, studio, storage, StatusCodes.Status400BadRequest, StudioPhotoCodes.Format, "The file isn't a JPEG, PNG or WebP picture.", cancellationToken);
        }

        photo.SizeBytes = size.Value;
        photo.Status = PhotoStatus.Scanning;
        await studio.SaveChangesAsync(cancellationToken);
        await jobs.EnqueueAsync(
            new ScanDraftPhoto(photo.Id),
            new EnqueueOptions { IdempotencyKey = $"studio-scan:{photo.Id:N}", Priority = JobPriority.Interactive },
            cancellationToken);
        return TypedResults.Ok(new PhotoResponse(photo.Id, Wire(photo.Status), null));
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> Remove(
        Guid id, StudioDbContext studio, CoreDbContext core, IObjectStorage storage, AuditLog audit, CancellationToken cancellationToken)
    {
        var photo = await studio.DraftPhotos.SingleOrDefaultAsync(p => p.Id == id, cancellationToken);
        if (photo is null)
        {
            return Problems.NotFound();
        }

        if (photo.DraftId is { } draftId)
        {
            var draft = await studio.Drafts.AsNoTracking().SingleAsync(d => d.Id == draftId, cancellationToken);
            if (draft.Status is not (DraftStatus.ToReview or DraftStatus.Writing))
            {
                return Problems.WithCode(StatusCodes.Status409Conflict, StudioErrorCodes.DraftClosed, "This draft was already decided.");
            }
        }

        await using var transaction = await core.BeginSharedTransactionAsync(studio, cancellationToken);
        studio.DraftPhotos.Remove(photo);
        await studio.SaveChangesAsync(cancellationToken);
        if (photo.DraftId is not null)
        {
            audit.Record(core, "studio.photo_removed", "draft", photo.DraftId.ToString(), before: new { photo.Id });
            await core.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        await storage.DeleteAsync([photo.StorageKey], cancellationToken);
        return TypedResults.NoContent();
    }

    private static async Task<ProblemHttpResult> DiscardAsync(
        DraftPhoto photo, StudioDbContext studio, IObjectStorage storage, int status, string code, string title, CancellationToken cancellationToken)
    {
        await storage.DeleteAsync([photo.StorageKey], cancellationToken);
        studio.DraftPhotos.Remove(photo);
        await studio.SaveChangesAsync(cancellationToken);
        return Problems.WithCode(status, code, title);
    }

    /// <summary>The file's own first bytes must match the type it claims (the name and header are not trusted).</summary>
    internal static bool MatchesType(ReadOnlySpan<byte> header, string contentType) => contentType switch
    {
        "image/jpeg" => header.Length >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF,
        "image/png" => header.Length >= 8 && header[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }),
        "image/webp" => header.Length >= 12 && header[..4].SequenceEqual("RIFF"u8) && header[8..12].SequenceEqual("WEBP"u8),
        _ => false,
    };

    public static string Wire(PhotoStatus status) => status switch
    {
        PhotoStatus.Ready => "ready",
        PhotoStatus.Rejected => "rejected",
        _ => "scanning",
    };
}

/// <summary>Scans an uploaded photo (job <c>studio.scan_photo</c>); only a clean one is ever shown or read by the writer.</summary>
public sealed class ScanDraftPhotoHandler(StudioDbContext studio, IObjectStorage storage, IMalwareScanner scanner) : IJobHandler<ScanDraftPhoto>
{
    public const string JobType = "studio.scan_photo";

    public async Task HandleAsync(ScanDraftPhoto payload, JobContext context, CancellationToken cancellationToken)
    {
        var photo = await studio.DraftPhotos.SingleOrDefaultAsync(p => p.Id == payload.PhotoId, cancellationToken);
        if (photo is null || photo.Status != PhotoStatus.Scanning)
        {
            return;
        }

        await using var stream = await storage.OpenReadAsync(photo.StorageKey, cancellationToken);
        if (stream is null)
        {
            photo.Status = PhotoStatus.Rejected;
            await studio.SaveChangesAsync(cancellationToken);
            return;
        }

        switch (await scanner.ScanAsync(stream, cancellationToken))
        {
            case ScanVerdict.Clean:
                photo.Status = PhotoStatus.Ready;
                break;
            case ScanVerdict.Infected:
                photo.Status = PhotoStatus.Rejected;
                await storage.DeleteAsync([photo.StorageKey], cancellationToken);
                break;
            default:
                // No scanner answered: stay hidden and let the queue try again later.
                throw new InvalidOperationException("The malware scanner is not available.");
        }

        await studio.SaveChangesAsync(cancellationToken);
    }
}
