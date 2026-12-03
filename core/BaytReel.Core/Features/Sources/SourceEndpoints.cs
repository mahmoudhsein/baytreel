using System.Text.Json;
using BaytReel.Core.Audit;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Features.Admin;
using BaytReel.Core.Jobs;
using BaytReel.Core.Listings;
using BaytReel.Core.Sources;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Verticals;
using BaytReel.Core.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BaytReel.Core.Features.Sources;

public sealed record SyncRunResponse(
    Guid Id,
    DateTimeOffset StartedAt,
    DateTimeOffset? FinishedAt,
    SyncRunStatus Status,
    int Found,
    int Created,
    int Updated,
    int Unchanged,
    int FailedPages,
    int MappingProblems,
    Dictionary<string, int> MissingFields,
    IReadOnlyList<string> IncompleteReasons,
    bool LayoutChanged,
    int MarkedPossiblyRemoved,
    int MarkedRemoved)
{
    public static SyncRunResponse From(SyncRun r) => new(
        r.Id, r.StartedAt, r.FinishedAt, r.Status, r.Found, r.Created, r.Updated, r.Unchanged, r.FailedPages,
        r.MappingProblems, r.MissingFields, r.IncompleteReasons, r.LayoutChanged, r.MarkedPossiblyRemoved, r.MarkedRemoved);
}

/// <summary>Source health (architecture §4.5): healthy when the last complete run is recent enough.</summary>
public sealed record SourceHealthResponse(
    Guid Id,
    string Name,
    ListingSourceKind Kind,
    bool Enabled,
    bool PermissionOnFile,
    bool Healthy,
    int? ExpectedListings,
    SyncRunResponse? LastRun,
    DateTimeOffset? LastCompleteRunAt,
    DateTimeOffset? FileUploadedAt = null,
    string? FileName = null,
    bool ReaderSetUp = true);

public sealed record SyncRunDetail(SyncRunResponse Run, IReadOnlyList<string> FailedUrls);

public sealed record CreateSourceRequest(
    string? Name,
    ListingSourceKind? Kind,
    string? Vertical,
    Dictionary<string, JsonElement>? Config,
    string? PermissionNote,
    int? NightlyHourUtc,
    string? WebsiteUrl = null);

/// <summary>A website source's reader map (architecture §4.5), set or replaced by a platform admin.</summary>
public sealed record UpdateSourceConfigRequest(Dictionary<string, JsonElement>? Config);

public static class SourceErrorCodes
{
    public const string SyncAlreadyQueued = "sync_already_queued";

    public const string NotAFileSource = "not_a_file_source";

    public const string FileNotUploaded = "file_not_uploaded";

    public const string FileTooLarge = "file_too_large";

    public const string FileFormat = "file_format";

    public const string NoFile = "no_file";

    /// <summary>A website source added with its address only; its reader map isn't set yet.</summary>
    public const string ReaderNotSetUp = "reader_not_set_up";

    public const string NotAWebsiteSource = "not_a_website_source";

    /// <summary>
    /// Stored when a platform admin adds a website source: adding it is their confirmation that the
    /// agency agreed to have its website read (architecture §4.5).
    /// </summary>
    public const string PermissionConfirmedOnCreate = "Confirmed by the platform admin who added this source.";
}

public static class SourceEndpoints
{
    public static IEndpointRouteBuilder MapSourceEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/sources").WithTags("Sources");
        group.MapGet("", List).RequireAgency().WithName("ListSources");
        group.MapGet("/{id:guid}/runs", Runs).RequireAgency(MemberRole.Manager).WithName("ListSyncRuns");
        group.MapGet("/{id:guid}/runs/{runId:guid}", Run).RequireAgency(MemberRole.Manager).WithName("GetSyncRun");
        group.MapPost("/{id:guid}/sync", SyncNow).RequireAgency(MemberRole.Manager).WithName("SyncSourceNow");

        app.MapPost("/api/admin/agencies/{agencyId:guid}/sources", Create).WithTags("Admin").RequirePlatformAdmin().WithName("AdminCreateSource");
        app.MapPut("/api/admin/sources/{id:guid}/config", UpdateConfig).WithTags("Admin").RequirePlatformAdmin().WithName("AdminUpdateSourceConfig");
        return app;
    }

    private static async Task<Ok<List<SourceHealthResponse>>> List(CoreDbContext db, TimeProvider time, IOptions<SyncOptions> options, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var sources = await db.ListingSources.AsNoTracking().OrderBy(s => s.Name).ToListAsync(cancellationToken);
        var result = new List<SourceHealthResponse>();
        foreach (var source in sources)
        {
            result.Add(await HealthAsync(db, source, now, options.Value, cancellationToken));
        }

        return TypedResults.Ok(result);
    }

    /// <summary>Last run, last complete run and health of one source (architecture §4.5, "Source health").</summary>
    internal static async Task<SourceHealthResponse> HealthAsync(
        CoreDbContext db, ListingSource source, DateTimeOffset now, SyncOptions options, CancellationToken cancellationToken)
    {
        var runs = db.Set<SyncRun>().AsNoTracking().Where(r => r.SourceId == source.Id);
        var last = await runs.OrderByDescending(r => r.StartedAt).FirstOrDefaultAsync(cancellationToken);
        var lastComplete = await runs.Where(r => r.Status == SyncRunStatus.Complete).OrderByDescending(r => r.StartedAt).FirstOrDefaultAsync(cancellationToken);
        return new SourceHealthResponse(
            source.Id,
            source.Name,
            source.Kind,
            source.Enabled,
            !string.IsNullOrWhiteSpace(source.PermissionNote),
            Healthy: lastComplete is not null && now - lastComplete.StartedAt <= options.HealthyWithin,
            lastComplete?.Found,
            last is null ? null : SyncRunResponse.From(last),
            lastComplete?.StartedAt,
            source.CurrentFileUploadedAt,
            source.CurrentFileName,
            ReaderSetUp(source));
    }

    private static bool ReaderSetUp(ListingSource source) =>
        source.Kind != ListingSourceKind.Website || WebsiteSourceConfig.IsReaderSetUp(source.Config);

    /// <summary>A file source syncs only once it has a file; a website source only once its reader is set up.</summary>
    internal static ProblemHttpResult? CheckCanSync(ListingSource source) =>
        source.Kind == ListingSourceKind.File && source.CurrentFileKey is null
            ? Problems.WithCode(StatusCodes.Status409Conflict, SourceErrorCodes.NoFile, "Upload a file before syncing this source.")
            : !ReaderSetUp(source)
                ? Problems.WithCode(StatusCodes.Status409Conflict, SourceErrorCodes.ReaderNotSetUp, "Set up this website's reader before syncing it.")
                : null;

    /// <summary>Queued or running syncs of a source (the payload is jsonb, so plain SQL).</summary>
    internal static Task<int> PendingSyncsAsync(CoreDbContext db, Guid sourceId, CancellationToken cancellationToken) =>
        db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM core.jobs
            WHERE type = {SyncRunner.JobType} AND status IN ('Queued', 'Running') AND payload->>'sourceId' = {sourceId.ToString()}
            """).SingleAsync(cancellationToken);

    private static async Task<Results<Ok<List<SyncRunResponse>>, ProblemHttpResult>> Runs(Guid id, CoreDbContext db, CancellationToken cancellationToken)
    {
        if (!await db.ListingSources.AnyAsync(s => s.Id == id, cancellationToken))
        {
            return Problems.NotFound();
        }

        var runs = await db.Set<SyncRun>().AsNoTracking()
            .Where(r => r.SourceId == id).OrderByDescending(r => r.StartedAt).Take(50).ToListAsync(cancellationToken);
        return TypedResults.Ok(runs.Select(SyncRunResponse.From).ToList());
    }

    private static async Task<Results<Ok<SyncRunDetail>, ProblemHttpResult>> Run(Guid id, Guid runId, CoreDbContext db, CancellationToken cancellationToken)
    {
        var run = await db.Set<SyncRun>().AsNoTracking().SingleOrDefaultAsync(r => r.Id == runId && r.SourceId == id, cancellationToken);
        return run is null ? Problems.NotFound() : TypedResults.Ok(new SyncRunDetail(SyncRunResponse.From(run), run.FailedUrls));
    }

    private static async Task<Results<Accepted, ProblemHttpResult>> SyncNow(Guid id, CoreDbContext db, IJobQueue queue, AuditLog audit, CancellationToken cancellationToken)
    {
        var source = await db.ListingSources.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, cancellationToken);
        if (source is null)
        {
            return Problems.NotFound();
        }

        if (CheckCanSync(source) is { } cannotSync)
        {
            return cannotSync;
        }

        if (await PendingSyncsAsync(db, id, cancellationToken) > 0)
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, SourceErrorCodes.SyncAlreadyQueued, "A sync of this source is already queued or running.");
        }

        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        await queue.EnqueueAsync(new SyncSource(id), new EnqueueOptions { Priority = JobPriority.Normal }, cancellationToken);
        audit.Record(db, "source.sync_requested", "listing_source", id.ToString());
        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return TypedResults.Accepted((string?)null);
    }

    /// <summary>Platform admin sets up an agency's source and its nightly sync schedule.</summary>
    private static async Task<Results<Created<SourceHealthResponse>, ValidationProblem, ProblemHttpResult>> Create(
        Guid agencyId,
        CreateSourceRequest request,
        IPlatformDb platformDb,
        IEnumerable<IListingSource> readers,
        VerticalRegistry verticals,
        AuditLog audit,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        var kind = request.Kind ?? ListingSourceKind.Website;
        var config = request.Config ?? [];
        var fromAddress = false;
        if (kind == ListingSourceKind.Website && config.Count == 0)
        {
            // The usual way: only the website's address; the reader map is added later.
            if (WebsiteSourceConfig.FromAddress(request.WebsiteUrl) is { } started)
            {
                config = started;
                fromAddress = true;
            }
            else
            {
                errors["websiteUrl"] = [string.IsNullOrWhiteSpace(request.WebsiteUrl) ? ValidationCodes.Required : ValidationCodes.InvalidUrl];
            }
        }

        var name = request.Name?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            name = kind switch
            {
                ListingSourceKind.File => "File",
                ListingSourceKind.Website when config.TryGetValue("baseUrl", out var url) && Uri.TryCreate(url.GetString(), UriKind.Absolute, out var parsed) =>
                    parsed.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? parsed.Host[4..] : parsed.Host,
                _ => "Website",
            };
        }
        else if (name.Length > 120)
        {
            errors["name"] = [ValidationCodes.TooLong];
        }

        var vertical = request.Vertical ?? Verticals.RealEstate.RealEstateVertical.VerticalId;
        if (!verticals.Exists(vertical))
        {
            errors["vertical"] = [ValidationCodes.Unsupported];
        }

        var reader = readers.SingleOrDefault(r => r.Kind == kind);
        if (reader is null)
        {
            errors["kind"] = [ValidationCodes.Unsupported];
        }
        else if (!fromAddress && !errors.ContainsKey("websiteUrl") && reader.Validate(config) is { Count: > 0 } problems)
        {
            errors["config"] = [.. problems];
        }

        if (request.NightlyHourUtc is < 0 or > 23)
        {
            errors["nightlyHourUtc"] = [ValidationCodes.OutOfRange];
        }

        if (request.PermissionNote?.Length > 500)
        {
            errors["permissionNote"] = [ValidationCodes.TooLong];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        await using var db = platformDb.Create();
        if (!await db.Agencies.AnyAsync(a => a.Id == agencyId, cancellationToken))
        {
            return Problems.NotFound();
        }

        var now = time.GetUtcNow();
        var source = new ListingSource
        {
            AgencyId = agencyId,
            Id = Guid.CreateVersion7(now),
            Kind = kind,
            Name = name!,
            Vertical = vertical,
            Config = config,
            PermissionNote = !string.IsNullOrWhiteSpace(request.PermissionNote) ? request.PermissionNote.Trim()
                : kind == ListingSourceKind.Website ? SourceErrorCodes.PermissionConfirmedOnCreate
                : null,
            CreatedAt = now,
        };
        db.ListingSources.Add(source);

        // Sources are read when an admin presses Sync now. A nightly schedule is set only when one is
        // asked for (never for a file source: re-reading the same file nightly would count listings
        // missing from it toward removal without anything having been read again).
        if (request.NightlyHourUtc is { } hour && kind != ListingSourceKind.File)
        {
            var firstRun = new DateTimeOffset(now.Year, now.Month, now.Day, hour, 0, 0, TimeSpan.Zero);
            db.Schedules.Add(new Schedule
            {
                Id = Guid.CreateVersion7(now),
                AgencyId = agencyId,
                Name = $"sync:{source.Id:N}",
                JobType = SyncRunner.JobType,
                Payload = JsonSerializer.Serialize(new SyncSource(source.Id), JsonDefaults.Options),
                Priority = (int)JobPriority.Bulk,
                Interval = TimeSpan.FromDays(1),
                NextRunAt = firstRun > now ? firstRun : firstRun.AddDays(1),
            });
        }

        audit.Record(db, "admin.source_created", "listing_source", source.Id.ToString(),
            after: new { source.Name, source.Kind, source.Vertical, PermissionOnFile = source.PermissionNote is not null },
            agencyId: agencyId, byPlatformAdmin: true);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["name"] = [ValidationCodes.NotAllowed] });
        }

        return TypedResults.Created($"/api/sources/{source.Id}", new SourceHealthResponse(
            source.Id, source.Name, source.Kind, source.Enabled, source.PermissionNote is not null, false, null, null, null,
            ReaderSetUp: ReaderSetUp(source)));
    }

    /// <summary>Sets a website source's reader map. The address it was added with stays unless the map names another.</summary>
    private static async Task<Results<Ok<SourceHealthResponse>, ValidationProblem, ProblemHttpResult>> UpdateConfig(
        Guid id,
        UpdateSourceConfigRequest request,
        IPlatformDb platformDb,
        IEnumerable<IListingSource> readers,
        AuditLog audit,
        TimeProvider time,
        IOptions<SyncOptions> options,
        CancellationToken cancellationToken)
    {
        await using var db = platformDb.Create();
        var source = await db.ListingSources.SingleOrDefaultAsync(s => s.Id == id, cancellationToken);
        if (source is null)
        {
            return Problems.NotFound();
        }

        if (source.Kind != ListingSourceKind.Website)
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, SourceErrorCodes.NotAWebsiteSource, "Only website sources have reader settings.");
        }

        var config = new Dictionary<string, JsonElement>(source.Config);
        foreach (var (key, value) in request.Config ?? [])
        {
            config[key] = value;
        }

        var reader = readers.Single(r => r.Kind == ListingSourceKind.Website);
        if (reader.Validate(config) is { Count: > 0 } problems)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["config"] = [.. problems] });
        }

        var before = source.Config;
        source.Config = config;
        audit.Record(db, "admin.source_config_updated", "listing_source", source.Id.ToString(),
            before: before, after: config, agencyId: source.AgencyId, byPlatformAdmin: true);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(await HealthAsync(db, source, time.GetUtcNow(), options.Value, cancellationToken));
    }
}
