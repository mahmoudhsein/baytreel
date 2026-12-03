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
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BaytReel.Core.Features.Admin;

public sealed record AdminSourceResponse(Guid AgencyId, string AgencyName, SourceHealthResponse Source);

public sealed record FileUploadResponse(string Key, string UploadUrl, string ContentType, long MaxBytes);

public sealed record CompleteFileUploadRequest(string? Key, string? FileName = null);

/// <summary>What an admin can change on a source. <c>TestLimit</c> null means syncs read every listing.</summary>
public sealed record UpdateSourceRequest(string? Name, int? TestLimit);

public sealed record DeleteSourceResponse(int ListingsDeleted);

/// <summary>Platform admin: every agency's sources with their health, and "sync now" for the first sync.</summary>
public static class AdminSourceEndpoints
{
    public static IEndpointRouteBuilder MapAdminSourceEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/admin/sources").WithTags("Admin").RequirePlatformAdmin();
        group.MapGet("", List).WithName("AdminListSources");
        group.MapPut("/{id:guid}", Update).WithName("AdminUpdateSource");
        group.MapDelete("/{id:guid}", Delete).WithName("AdminDeleteSource");
        group.MapPost("/{id:guid}/sync", SyncNow).WithName("AdminSyncSource");
        group.MapPost("/{id:guid}/stop", Stop).WithName("AdminStopSourceSync");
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

    private static async Task<Results<Accepted, ProblemHttpResult>> SyncNow(
        Guid id, IPlatformDb platformDb, IPlatformJobQueue queue, AuditLog audit, CancellationToken cancellationToken)
    {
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

        await queue.EnqueueAsync(source.AgencyId, new SyncSource(id), new EnqueueOptions { Priority = JobPriority.Normal }, cancellationToken);
        audit.Record(db, "admin.source_sync_requested", "listing_source", id.ToString(), agencyId: source.AgencyId, byPlatformAdmin: true);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Accepted((string?)null);
    }

    private static async Task<Results<Ok<SourceHealthResponse>, ValidationProblem, ProblemHttpResult>> Update(
        Guid id, UpdateSourceRequest request, IPlatformDb platformDb, AuditLog audit, TimeProvider time, IOptions<SyncOptions> options, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        var name = request.Name?.Trim() ?? "";
        if (name.Length == 0) errors["name"] = [ValidationCodes.Required];
        else if (name.Length > 120) errors["name"] = [ValidationCodes.TooLong];
        if (request.TestLimit is < 1 or > ListingSource.MaxTestLimit) errors["testLimit"] = [ValidationCodes.OutOfRange];
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        await using var db = platformDb.Create();
        var source = await db.ListingSources.SingleOrDefaultAsync(s => s.Id == id, cancellationToken);
        if (source is null)
        {
            return Problems.NotFound();
        }

        var before = new { source.Name, source.TestLimit };
        source.Name = name;
        source.TestLimit = request.TestLimit;
        audit.Record(db, "admin.source_updated", "listing_source", id.ToString(), before, new { source.Name, source.TestLimit },
            agencyId: source.AgencyId, byPlatformAdmin: true);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["name"] = [ValidationCodes.NotAllowed] });
        }

        return TypedResults.Ok(await SourceEndpoints.HealthAsync(db, source, time.GetUtcNow(), options.Value, cancellationToken));
    }

    /// <summary>
    /// Deletes a source with its sync runs, raw pages and import files, and the listings only it
    /// brought in (their versions and findings go with them). Listings another source also reads stay.
    /// Refused while a sync of it is queued or running.
    /// </summary>
    private static async Task<Results<Ok<DeleteSourceResponse>, ProblemHttpResult>> Delete(
        Guid id, IPlatformDb platformDb, S3Store storage, AuditLog audit, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        await using var db = platformDb.Create();
        var source = await db.ListingSources.SingleOrDefaultAsync(s => s.Id == id, cancellationToken);
        if (source is null)
        {
            return Problems.NotFound();
        }

        if (await SourceEndpoints.PendingSyncsAsync(db, id, cancellationToken) > 0)
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, SourceErrorCodes.SyncAlreadyQueued, "A sync of this source is queued or running; delete it once it has finished.");
        }

        var runIds = await db.SyncRuns.Where(r => r.SourceId == id).Select(r => r.Id).ToListAsync(cancellationToken);
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        var listings = await db.Database.ExecuteSqlAsync($"""
            DELETE FROM core.listings l
            WHERE l.agency_id = {source.AgencyId}
              AND EXISTS (SELECT 1 FROM core.source_listings s WHERE s.agency_id = l.agency_id AND s.listing_id = l.id AND s.source_id = {id})
              AND NOT EXISTS (SELECT 1 FROM core.source_listings o WHERE o.agency_id = l.agency_id AND o.listing_id = l.id AND o.source_id <> {id})
            """, cancellationToken);
        await db.Schedules.Where(s => s.AgencyId == source.AgencyId && s.Name == $"sync:{id:N}").ExecuteDeleteAsync(cancellationToken);
        db.ListingSources.Remove(source);
        audit.Record(db, "admin.source_deleted", "listing_source", id.ToString(),
            before: new { source.Name, source.Kind, ListingsDeleted = listings }, agencyId: source.AgencyId, byPlatformAdmin: true);
        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);

        // Files go after the rows: a failure here leaves only unreferenced objects, which never show.
        try
        {
            foreach (var runId in runIds)
            {
                await storage.DeleteFolderAsync($"agencies/{source.AgencyId:D}/sync/{runId:N}/", CancellationToken.None);
            }

            await storage.DeleteFolderAsync(FolderOf(source), CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            loggers.CreateLogger(typeof(AdminSourceEndpoints)).LogWarning(ex, "Files of deleted source {SourceId} couldn't all be deleted", id);
        }

        return TypedResults.Ok(new DeleteSourceResponse(listings));
    }

    /// <summary>
    /// Stops a queued or running sync: the job is marked failed ("stopped"), and a running sync sees
    /// that within seconds and ends its run as incomplete. Nothing it already read is undone.
    /// </summary>
    private static async Task<Results<NoContent, ProblemHttpResult>> Stop(
        Guid id, IPlatformDb platformDb, AuditLog audit, TimeProvider time, CancellationToken cancellationToken)
    {
        await using var db = platformDb.Create();
        var source = await db.ListingSources.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, cancellationToken);
        if (source is null)
        {
            return Problems.NotFound();
        }

        var now = time.GetUtcNow();
        var stopped = await db.Database.ExecuteSqlAsync($"""
            UPDATE core.jobs
            SET status = 'Failed', last_error = {SyncRunner.StoppedByAdmin}, locked_by = NULL, locked_until = NULL, finished_at = {now}, updated_at = {now}
            WHERE type = {SyncRunner.JobType} AND status IN ('Queued', 'Running') AND payload->>'sourceId' = {id.ToString()}
            """, cancellationToken);
        if (stopped > 0)
        {
            audit.Record(db, "admin.source_sync_stopped", "listing_source", id.ToString(), agencyId: source.AgencyId, byPlatformAdmin: true);
            await db.SaveChangesAsync(cancellationToken);
        }

        return TypedResults.NoContent();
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
