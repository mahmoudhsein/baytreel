using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BaytReel.Core.Common;
using BaytReel.Core.Ai;
using BaytReel.Core.Checks;
using BaytReel.Core.Data;
using BaytReel.Core.Jobs;
using BaytReel.Core.Listings;
using BaytReel.Core.Storage;
using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BaytReel.Core.Sources;

public sealed class SyncOptions
{
    public const string SectionName = "Sync";

    /// <summary>A run with a larger share of failed pages is incomplete.</summary>
    public double MaxFailedShare { get; set; } = 0.02;

    /// <summary>Listings found must be within this share of the previous complete run...</summary>
    public double CountBand { get; set; } = 0.10;

    /// <summary>...or within this many listings, whichever is larger.</summary>
    public int CountBandMin { get; set; } = 50;

    /// <summary>A key field missing on this many more percentage points of listings than last time flags a layout change.</summary>
    public double MaxMissingFieldJump { get; set; } = 0.20;

    public int PossiblyRemovedAfter { get; set; } = 2;

    public int RemovedAfter { get; set; } = 3;

    /// <summary>A source whose last complete run is older than this is unhealthy (Fix runs refuse to start).</summary>
    public TimeSpan HealthyWithin { get; set; } = TimeSpan.FromDays(3);

    public int KeepFailedUrls { get; set; } = 100;
}

/// <summary>Payload of the sync job for one source; runs with the source's agency as tenant.</summary>
/// <param name="Limit">Only from jobs queued before the test limit became a source setting; it is copied onto the source.</param>
public sealed record SyncSource(Guid SourceId, int? Limit = null);

/// <summary>
/// The shared part of every sync (architecture §4.5): reads the source, stores raw pages, upserts
/// listings, decides whether the run is complete, and only then counts missing listings toward
/// removal. An incomplete run never removes anything.
/// </summary>
public sealed class SyncRunner(
    CoreDbContext db,
    ListingStore store,
    IEnumerable<IListingSource> sources,
    IObjectStorage storage,
    IJobQueue jobs,
    IEnumerable<ISyncFinishedListener> listeners,
    ReaderMapDetector detector,
    ApiMapDetector apiDetector,
    ITenantContext tenant,
    IPlatformDb platformDb,
    TimeProvider time,
    IOptions<SyncOptions> options,
    ILogger<SyncRunner> logger) : IJobHandler<SyncSource>
{
    public const string JobType = "core.sync_source";

    /// <summary>How often a running sync checks whether an admin pressed Stop.</summary>
    internal static readonly TimeSpan StopCheckInterval = TimeSpan.FromSeconds(5);

    /// <summary>The job's last error when an admin stops a sync.</summary>
    public const string StoppedByAdmin = "Stopped by a platform admin.";

    /// <summary>Fields whose extraction rate signals a layout change.</summary>
    internal static readonly string[] KeyFields = ["ref", "title", "price", "location", "photos"];

    public async Task HandleAsync(SyncSource payload, JobContext context, CancellationToken cancellationToken)
    {
        var source = await db.ListingSources.AsNoTracking().SingleOrDefaultAsync(s => s.Id == payload.SourceId, cancellationToken)
            ?? throw new PermanentJobFailureException("The source no longer exists.");
        if (payload.Limit is { } limit && source.TestLimit is null)
        {
            // A test sync queued by the earlier "?limit=" keeps its limit, now as the source's (shown and editable).
            await db.ListingSources.Where(s => s.Id == source.Id).ExecuteUpdateAsync(u => u.SetProperty(s => s.TestLimit, limit), cancellationToken);
            source.TestLimit = limit;
        }

        await RunAsync(source, context.JobId, cancellationToken);
    }

    public async Task<SyncRun> RunAsync(ListingSource source, Guid? jobId, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var agencyId = tenant.AgencyId ?? throw new InvalidOperationException("A sync runs for an agency.");
        // The same job running again (its worker restarted or was redeployed) goes on with the run it began.
        var resumed = jobId is { } job
            ? await db.SyncRuns.SingleOrDefaultAsync(r => r.SourceId == source.Id && r.Status == SyncRunStatus.Running && r.JobId == job, cancellationToken)
            : null;
        var run = resumed ?? new SyncRun { Id = Guid.CreateVersion7(), SourceId = source.Id, JobId = jobId, StartedAt = time.GetUtcNow() };
        // Only one sync of a source runs at a time, so any other run still "running" was cut off for good.
        var now = time.GetUtcNow();
        await db.SyncRuns.Where(r => r.SourceId == source.Id && r.Status == SyncRunStatus.Running && r.Id != run.Id)
            .ExecuteUpdateAsync(u => u
                .SetProperty(r => r.Status, SyncRunStatus.Incomplete)
                .SetProperty(r => r.FinishedAt, now)
                .SetProperty(r => r.IncompleteReasons, new List<string> { "interrupted" }), cancellationToken);
        if (resumed is null)
        {
            db.Add(run);
            await db.SaveChangesAsync(cancellationToken);
        }

        // Stop (admin) marks the job finished; the watcher then cancels the reading, wherever it is.
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var watching = new CancellationTokenSource();
        var stopped = jobId is { } stopJob && await StopRequestedAsync(stopJob, cancellationToken);
        var watcher = jobId is { } watchJob && !stopped ? WatchForStopAsync(watchJob, stop, watching.Token) : Task.CompletedTask;

        var missing = KeyFields.ToDictionary(f => f, _ => 0);
        var progress = resumed is null ? NewProgress(agencyId, run) : await ResumeAsync(agencyId, source, run, missing, cancellationToken);
        string? fatal = null;
        // Testing only (the source's test limit): stop after this many listings; the run then counts as incomplete.
        var limit = source.TestLimit;
        var limited = run.Found > 0 && run.Found >= limit;
        try
        {
            if (stopped || limited)
            {
                // Stopped before it began, or an earlier attempt already read the test limit.
            }
            else if (!source.Enabled)
            {
                fatal = "source_disabled";
            }
            else if (source.Kind == ListingSourceKind.Website && string.IsNullOrWhiteSpace(source.PermissionNote))
            {
                fatal = "no_permission_on_file";
            }
            else
            {
                if (source.Kind == ListingSourceKind.Website && WebsiteSourceConfig.IsReaderSetUp(source.Config)
                    && ReaderMapDetector.IsOutdated(source.Config))
                {
                    // The AI made this map before the detector learned something new: work it out again. If that
                    // fails, the old map still reads the site, so the sync goes on with it.
                    logger.LogInformation("Reader map for source {SourceId} is from an older detector; working it out again", source.Id);
                    var oldMap = source.Config;
                    source.Config = ReaderMapDetector.ForgetMap(oldMap);
                    try
                    {
                        source = await DetectReaderAsync(source, stop.Token);
                    }
                    catch (Exception ex) when (ex is ReaderDetectionException or Ai.AiUnavailableException or Ai.AiBudgetExceededException)
                    {
                        logger.LogWarning("Working out source {SourceId}'s reader again failed ({Error}); keeping its old map", source.Id, ex.GetType().Name);
                        source.Config = oldMap;
                    }
                }

                if ((source.Kind == ListingSourceKind.Website && !WebsiteSourceConfig.IsReaderSetUp(source.Config))
                    || (source.Kind == ListingSourceKind.Api && !ApiSourceConfig.IsReaderSetUp(source.Config)))
                {
                    // Added with its address only: work out where the listings are first.
                    source = await DetectReaderAsync(source, stop.Token);
                }

                var reader = sources.SingleOrDefault(s => s.Kind == source.Kind)
                    ?? throw new SourceFatalException("no_reader", $"No reader for {source.Kind} sources.");
                await foreach (var record in reader.ReadAsync(source, progress, stop.Token))
                {
                    switch (record)
                    {
                        case SourceFailure failure:
                            run.FailedPages++;
                            if (run.FailedUrls.Count < settings.KeepFailedUrls)
                            {
                                run.FailedUrls.Add($"{failure.Url} {failure.Code}");
                            }

                            break;
                        case SourceItemRecord item:
                            run.Found++;
                            await StoreRawAsync(agencyId, run, item, stop.Token);
                            var result = await store.UpsertFromSourceAsync(source, item.Item, stop.Token);
                            run.MappingProblems += result.Problems.Count;
                            switch (result.Outcome)
                            {
                                case UpsertOutcome.Created: run.Created++; break;
                                case UpsertOutcome.Updated: run.Updated++; break;
                                default: run.Unchanged++; break;
                            }

                            CountMissing(item.Item.Content, missing);
                            if (run.Found >= limit)
                            {
                                limited = true;
                            }

                            if (run.Found % 10 == 0)
                            {
                                // Progress shows on the admin page as the run goes.
                                await db.SaveChangesAsync(stop.Token);
                            }

                            if (run.Found % 200 == 0)
                            {
                                // Keep the context small on an 8,000-listing run.
                                db.ChangeTracker.Clear();
                                db.Attach(run);
                            }

                            break;
                    }

                    if (limited)
                    {
                        break;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            stopped = true;
            logger.LogInformation("Sync of source {SourceId} stopped by an admin", source.Id);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The worker is shutting down: the run stays "running", and the job's next attempt goes on with it.
            await watching.CancelAsync();
            await watcher;
            await db.SaveChangesAsync(CancellationToken.None);
            throw;
        }
        catch (SourceFatalException ex)
        {
            fatal = ex.Code;
            logger.LogWarning(ex, "Sync of source {SourceId} stopped: {Code}", source.Id, ex.Code);
        }
        catch (ReaderDetectionException ex)
        {
            fatal = "reader_" + ex.Code;
            logger.LogWarning("Reader map for source {SourceId} couldn't be worked out: {Code}", source.Id, ex.Code);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            // The API key was stored with a key ring this host can't read; the admin adds the source again.
            fatal = "api_key_unreadable";
        }
        catch (AiBudgetExceededException)
        {
            fatal = "ai_budget_exceeded";
        }
        catch (AiUnavailableException ex)
        {
            fatal = "ai_unavailable";
            logger.LogWarning(ex, "Reader map for source {SourceId}: the AI gave no usable answer ({Code})", source.Id, ex.Code);
        }

        await watching.CancelAsync();
        await watcher;

        // A map the AI worked out that now reads nothing is worked out again on the next sync.
        if (source.Kind is ListingSourceKind.Website or ListingSourceKind.Api && ReaderMapDetector.IsDetected(source.Config)
            && !stopped && (fatal is "index_unavailable" or "sitemap_invalid" || (fatal is null && run.Found == 0)))
        {
            var stale = await db.ListingSources.SingleAsync(s => s.Id == source.Id, CancellationToken.None);
            stale.Config = source.Kind == ListingSourceKind.Api ? ApiMapDetector.ForgetMap(stale.Config) : ReaderMapDetector.ForgetMap(stale.Config);
            logger.LogInformation("Reader map for source {SourceId} read nothing; it will be worked out again", source.Id);
        }

        run.MissingFields = missing;
        var previous = await db.Set<SyncRun>().AsNoTracking()
            .Where(r => r.SourceId == source.Id && r.Status == SyncRunStatus.Complete && r.Id != run.Id)
            .OrderByDescending(r => r.StartedAt)
            .FirstOrDefaultAsync(cancellationToken);
        run.IncompleteReasons = Completeness(run, previous, fatal, settings);
        if (stopped)
        {
            run.IncompleteReasons.Insert(0, "stopped");
        }

        if (limited)
        {
            // A test run read only part of the source: it must never count toward removals.
            run.IncompleteReasons.Insert(0, $"test_limit:{limit}");
        }

        run.LayoutChanged = run.IncompleteReasons.Contains("layout_changed");
        run.Status = run.IncompleteReasons.Count == 0 ? SyncRunStatus.Complete : SyncRunStatus.Incomplete;

        if (run.Status == SyncRunStatus.Complete)
        {
            (run.MarkedPossiblyRemoved, run.MarkedRemoved) = await store.MarkMissingAsync(
                source, run.StartedAt, settings.PossiblyRemovedAfter, settings.RemovedAfter, cancellationToken);
        }
        else
        {
            // The platform admin sees it on the admin page; notifications come later.
            logger.LogWarning("Sync of source {SourceId} incomplete: {Reasons}", source.Id, string.Join(", ", run.IncompleteReasons));
        }

        run.FinishedAt = time.GetUtcNow();
        await db.SaveChangesAsync(CancellationToken.None);
        if (run.Found > 0)
        {
            // Checks look at the whole agency (duplicates, price groups), so they run after every sync that read listings.
            await jobs.EnqueueAsync(new CheckListings(run.Id), new EnqueueOptions { IdempotencyKey = $"check_listings:{run.Id:N}" }, CancellationToken.None);
            foreach (var listener in listeners)
            {
                await listener.OnSyncFinishedAsync(run, CancellationToken.None);
            }
        }

        return run;
    }

    private SyncProgress NewProgress(Guid agencyId, SyncRun run) => new() { SaveDiscoveryAsync = (c, ct) => SaveDiscoveryAsync(agencyId, run, c, ct) };

    /// <summary>
    /// Picks up a run an earlier attempt of the same job began: what it stored counts (listings seen since the run
    /// started), those pages aren't read again, and discovery goes on from its last checkpoint.
    /// </summary>
    private async Task<SyncProgress> ResumeAsync(Guid agencyId, ListingSource source, SyncRun run, Dictionary<string, int> missing, CancellationToken cancellationToken)
    {
        var seen = db.Set<SourceListing>().Where(s => s.SourceId == source.Id && s.LastSeenAt >= run.StartedAt);
        var alreadyRead = (await seen.Select(s => s.ExternalId).ToListAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);
        var listings = db.Set<Listing>().Where(l => seen.Select(s => s.ListingId).Contains(l.Id));
        missing["ref"] = await listings.CountAsync(l => l.Ref == null, cancellationToken);
        missing["title"] = await listings.CountAsync(l => l.Title == null, cancellationToken);
        missing["price"] = await listings.CountAsync(l => l.PriceAmount == null, cancellationToken);
        missing["location"] = await listings.CountAsync(l => l.Location == null, cancellationToken);
        missing["photos"] = await listings.CountAsync(l => !l.Photos.Any(), cancellationToken);

        // Progress was saved every few listings; the ones stored after the last save count as unchanged.
        run.Unchanged += Math.Max(0, alreadyRead.Count - run.Found);
        run.Found = alreadyRead.Count;

        DiscoveryCheckpoint? discovery = null;
        try
        {
            await using var stream = await storage.OpenReadAsync(DiscoveryKey(agencyId, run), cancellationToken);
            discovery = stream is null ? null : await JsonSerializer.DeserializeAsync<DiscoveryCheckpoint>(stream, JsonDefaults.Options, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "The discovery checkpoint of run {RunId} couldn't be read; finding pages again", run.Id);
        }

        logger.LogInformation("Sync run {RunId} of source {SourceId} goes on after a restart: {Read} listings already read, discovery {Discovery}",
            run.Id, source.Id, alreadyRead.Count, discovery is null ? "from the start" : discovery.Complete ? "done" : $"at page {discovery.NextPage}");
        await db.SaveChangesAsync(cancellationToken);
        return new SyncProgress { AlreadyRead = alreadyRead, Discovery = discovery, SaveDiscoveryAsync = (c, ct) => SaveDiscoveryAsync(agencyId, run, c, ct) };
    }

    private async Task SaveDiscoveryAsync(Guid agencyId, SyncRun run, DiscoveryCheckpoint checkpoint, CancellationToken cancellationToken)
    {
        try
        {
            var json = JsonSerializer.SerializeToUtf8Bytes(checkpoint, JsonDefaults.Options);
            await storage.PutAsync(DiscoveryKey(agencyId, run), new MemoryStream(json), "application/json", cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Only a shortcut for a restart; the sync goes on without it.
            logger.LogWarning(ex, "Saving the discovery checkpoint of run {RunId} failed", run.Id);
        }
    }

    /// <summary>Next to the run's raw pages, so the same 30-day cleanup removes it.</summary>
    private static string DiscoveryKey(Guid agencyId, SyncRun run) => StorageKeys.For(agencyId, "sync", run.Id.ToString("N"), "discovery.json");

    private async Task<bool> StopRequestedAsync(Guid jobId, CancellationToken cancellationToken)
    {
        await using var platform = platformDb.Create();
        var status = await platform.Database.SqlQuery<string>($"""SELECT status AS "Value" FROM core.jobs WHERE id = {jobId}""")
            .SingleOrDefaultAsync(cancellationToken);
        return status is not null && status != JobSql.Status(JobStatus.Running);
    }

    private async Task WatchForStopAsync(Guid jobId, CancellationTokenSource stop, CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                await Task.Delay(StopCheckInterval, time, cancellationToken);
                if (await StopRequestedAsync(jobId, cancellationToken))
                {
                    await stop.CancelAsync();
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The run finished first.
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Checking whether sync job {JobId} was stopped failed", jobId);
        }
    }

    private async Task<ListingSource> DetectReaderAsync(ListingSource source, CancellationToken cancellationToken)
    {
        var config = source.Kind == ListingSourceKind.Api
            ? await apiDetector.DetectAsync(source, cancellationToken)
            : await detector.DetectAsync(source, cancellationToken);
        var tracked = await db.ListingSources.SingleAsync(s => s.Id == source.Id, cancellationToken);
        tracked.Config = config;
        await db.SaveChangesAsync(cancellationToken);
        // Read with the tracked source: detaching it would detach the run that belongs to it.
        return tracked;
    }

    /// <summary>The completeness rules of architecture §4.5, step 4. An empty list means complete.</summary>
    internal static List<string> Completeness(SyncRun run, SyncRun? previous, string? fatal, SyncOptions settings)
    {
        var reasons = new List<string>();
        if (fatal is not null)
        {
            reasons.Add("fatal:" + fatal);
        }

        var attempted = run.Found + run.FailedPages;
        if (attempted == 0 && fatal is null)
        {
            reasons.Add("nothing_found");
        }

        if (attempted > 0 && (double)run.FailedPages / attempted > settings.MaxFailedShare)
        {
            reasons.Add("failed_pages");
        }

        if (previous is not null && run.Found > 0)
        {
            var band = Math.Max(settings.CountBandMin, previous.Found * settings.CountBand);
            if (Math.Abs(run.Found - previous.Found) > band)
            {
                reasons.Add("count_out_of_band");
            }

            if (previous.Found > 0 && KeyFields.Any(f =>
                    (double)run.MissingFields.GetValueOrDefault(f) / run.Found
                    - (double)previous.MissingFields.GetValueOrDefault(f) / previous.Found > settings.MaxMissingFieldJump))
            {
                reasons.Add("layout_changed");
            }
        }

        return reasons;
    }

    private static void CountMissing(ListingContent content, Dictionary<string, int> missing)
    {
        if (content.Ref is null) missing["ref"]++;
        if (content.Title is null) missing["title"]++;
        if (content.PriceAmount is null) missing["price"]++;
        if (content.Location is null) missing["location"]++;
        if (content.PhotoUrls.Count == 0) missing["photos"]++;
    }

    /// <summary>Raw pages are kept for debugging; the retention job deletes them after 30 days.</summary>
    private async Task StoreRawAsync(Guid agencyId, SyncRun run, SourceItemRecord item, CancellationToken cancellationToken)
    {
        if (item.Raw is not { Length: > 0 } raw)
        {
            return;
        }

        var name = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(item.Item.ExternalId)))[..32];
        var key = StorageKeys.For(agencyId, "sync", run.Id.ToString("N"), name + ".html");
        try
        {
            await storage.PutAsync(key, new MemoryStream(raw), "text/html", cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Debug copies only; a storage hiccup must not fail the sync.
            logger.LogWarning(ex, "Storing a raw page of run {RunId} failed", run.Id);
        }
    }
}
