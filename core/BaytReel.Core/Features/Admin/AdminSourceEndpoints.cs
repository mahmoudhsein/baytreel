using BaytReel.Core.Audit;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Features.Sources;
using BaytReel.Core.Jobs;
using BaytReel.Core.Listings;
using BaytReel.Core.Sources;
using BaytReel.Core.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BaytReel.Core.Features.Admin;

public sealed record AdminSourceResponse(Guid AgencyId, string AgencyName, SourceHealthResponse Source);

public sealed record FileUploadResponse(string Key, string UploadUrl, string ContentType, long MaxBytes);

public sealed record CompleteFileUploadRequest(string? Key, string? FileName = null);

/// <summary>Platform admin: every agency's sources with their health, and "sync now" for the first sync.</summary>
public static class AdminSourceEndpoints
{
    public static IEndpointRouteBuilder MapAdminSourceEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/admin/sources").WithTags("Admin").RequirePlatformAdmin();
        group.MapGet("", List).WithName("AdminListSources");
        group.MapPost("/{id:guid}/sync", SyncNow).WithName("AdminSyncSource");
        group.MapPost("/{id:guid}/file", StartFileUpload).WithName("AdminStartSourceFileUpload");
        group.MapPost("/{id:guid}/file/complete", CompleteFileUpload).WithName("AdminCompleteSourceFileUpload");
        return app;
    }

    private static async Task<Ok<List<AdminSourceResponse>>> List(
        IPlatformDb platformDb, TimeProvider time, IOptions<SyncOptions> options, CancellationToken cancellationToken)
    {
        await using var db = platformDb.Create();
        var now = time.GetUtcNow();
        var sources = await (from s in db.ListingSources.AsNoTracking()
                             join a in db.Agencies.AsNoTracking() on s.AgencyId equals a.Id
                             orderby a.Name, s.Name
                             select new { Source = s, AgencyName = a.Name }).ToListAsync(cancellationToken);
        var result = new List<AdminSourceResponse>();
        foreach (var row in sources)
        {
            result.Add(new AdminSourceResponse(row.Source.AgencyId, row.AgencyName,
                await SourceEndpoints.HealthAsync(db, row.Source, now, options.Value, cancellationToken)));
        }

        return TypedResults.Ok(result);
    }

    private static async Task<Results<Accepted, ValidationProblem, ProblemHttpResult>> SyncNow(
        Guid id, int? limit, IPlatformDb platformDb, IPlatformJobQueue queue, AuditLog audit, CancellationToken cancellationToken)
    {
        // ?limit=N: for trying a source out, read only the first N listings (the run counts as incomplete). Temporary.
        if (limit is < 1 or > SyncSource.MaxLimit)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["limit"] = [ValidationCodes.OutOfRange] });
        }

        await using var db = platformDb.Create();
        var source = await db.ListingSources.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, cancellationToken);
        if (source is null)
        {
            return Problems.NotFound();
        }

        if (SourceEndpoints.CheckCanSync(source) is { } cannotSync)
        {
            return cannotSync;
        }

        if (await SourceEndpoints.PendingSyncsAsync(db, id, cancellationToken) > 0)
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, SourceErrorCodes.SyncAlreadyQueued, "A sync of this source is already queued or running.");
        }

        await queue.EnqueueAsync(source.AgencyId, new SyncSource(id, limit), new EnqueueOptions { Priority = JobPriority.Normal }, cancellationToken);
        audit.Record(db, "admin.source_sync_requested", "listing_source", id.ToString(), agencyId: source.AgencyId, byPlatformAdmin: true);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Accepted((string?)null);
    }

    private const string ImportContentType = "application/x-ndjson";

    private static string FolderOf(ListingSource source) => $"agencies/{source.AgencyId:D}/imports/{source.Id:N}/";

    /// <summary>A pre-signed URL for the browser to PUT an import file straight to storage (the API never handles the bytes).</summary>
    private static async Task<Results<Ok<FileUploadResponse>, ProblemHttpResult>> StartFileUpload(
        Guid id, IPlatformDb platformDb, S3Store storage, IOptions<FileSourceOptions> options, TimeProvider time, CancellationToken cancellationToken)
    {
        await using var db = platformDb.Create();
        var source = await db.ListingSources.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, cancellationToken);
        if (source is null)
        {
            return Problems.NotFound();
        }

        if (source.Kind != ListingSourceKind.File)
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, SourceErrorCodes.NotAFileSource, "Only a file source takes uploads.");
        }

        var key = FolderOf(source) + Guid.CreateVersion7(time.GetUtcNow()).ToString("N") + ".jsonl";
        return TypedResults.Ok(new FileUploadResponse(key, storage.PresignPut(key, ImportContentType), ImportContentType, options.Value.MaxBytes));
    }

    /// <summary>
    /// Checks the uploaded file (size, header line), makes it the source's current file and deletes the
    /// previous one. Nothing syncs until the admin presses Sync now.
    /// </summary>
    private static async Task<Results<Accepted, ValidationProblem, ProblemHttpResult>> CompleteFileUpload(
        Guid id,
        CompleteFileUploadRequest request,
        IPlatformDb platformDb,
        S3Store storage,
        AuditLog audit,
        IOptions<FileSourceOptions> options,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        await using var db = platformDb.Create();
        var source = await db.ListingSources.SingleOrDefaultAsync(s => s.Id == id, cancellationToken);
        if (source is null)
        {
            return Problems.NotFound();
        }

        if (source.Kind != ListingSourceKind.File)
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, SourceErrorCodes.NotAFileSource, "Only a file source takes uploads.");
        }

        var key = request.Key?.Trim();
        if (string.IsNullOrEmpty(key) || !key.StartsWith(FolderOf(source), StringComparison.Ordinal)
            || !key.EndsWith(".jsonl", StringComparison.Ordinal) || key.Contains("..", StringComparison.Ordinal) || key == source.CurrentFileKey)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["key"] = [ValidationCodes.NotAllowed] });
        }

        var size = await storage.GetSizeAsync(key, cancellationToken);
        if (size is null)
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, SourceErrorCodes.FileNotUploaded, "The file hasn't reached storage.");
        }

        if (size > options.Value.MaxBytes)
        {
            await storage.DeleteAsync([key], cancellationToken);
            return Problems.WithCode(StatusCodes.Status400BadRequest, SourceErrorCodes.FileTooLarge, "The file is too large.");
        }

        // The content is checked, not the name: the first line must be the import header.
        await using (var stream = await storage.OpenReadAsync(key, cancellationToken))
        {
            using var reader = new StreamReader(stream!);
            try
            {
                FileSource.ParseHeader(await reader.ReadLineAsync(cancellationToken));
            }
            catch (SourceFatalException)
            {
                await storage.DeleteAsync([key], cancellationToken);
                return Problems.WithCode(StatusCodes.Status400BadRequest, SourceErrorCodes.FileFormat, "The file isn't in the BaytReel import format.");
            }
        }

        // A queued or running sync reads the current file, which this upload would delete.
        if (await SourceEndpoints.PendingSyncsAsync(db, id, cancellationToken) > 0)
        {
            await storage.DeleteAsync([key], cancellationToken);
            return Problems.WithCode(StatusCodes.Status409Conflict, SourceErrorCodes.SyncAlreadyQueued, "A sync of this source is queued or running; upload once it finishes.");
        }

        var previous = source.CurrentFileKey;
        source.CurrentFileKey = key;
        source.CurrentFileUploadedAt = time.GetUtcNow();
        source.CurrentFileName = CleanFileName(request.FileName);
        audit.Record(db, "admin.source_file_uploaded", "listing_source", id.ToString(),
            after: new { Bytes = size, source.CurrentFileName }, agencyId: source.AgencyId, byPlatformAdmin: true);
        await db.SaveChangesAsync(cancellationToken);
        if (previous is not null)
        {
            await storage.DeleteAsync([previous], cancellationToken);
        }

        return TypedResults.Accepted((string?)null);
    }

    /// <summary>The name only (no folders), without control characters, at most 200 characters.</summary>
    internal static string? CleanFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var last = name.Replace('\\', '/').Split('/').Last();
        var clean = new string(last.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return clean.Length == 0 ? null : clean.Length > 200 ? clean[..200] : clean;
    }
}
