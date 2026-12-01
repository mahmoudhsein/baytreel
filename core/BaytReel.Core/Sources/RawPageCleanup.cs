using BaytReel.Core.Data;
using BaytReel.Core.Jobs;
using BaytReel.Core.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BaytReel.Core.Sources;

public sealed class RetentionOptions
{
    public const string SectionName = "Retention";

    /// <summary>How long raw scraped pages stay in object storage (architecture §9, "Retention").</summary>
    public TimeSpan RawPages { get; set; } = TimeSpan.FromDays(30);
}

/// <summary>Payload of the daily platform job that deletes old raw pages.</summary>
public sealed record DeleteRawPages;

/// <summary>
/// Deletes the raw pages a sync run stored (<c>agencies/{agency}/sync/{run}/</c>) once the run is
/// older than <see cref="RetentionOptions.RawPages"/>, and marks the run so it isn't listed again.
/// Running twice is harmless: deleting an empty folder deletes nothing.
/// </summary>
internal sealed class RawPageCleanup(IPlatformDb platformDb, S3Store storage, TimeProvider time, IOptions<RetentionOptions> options, ILogger<RawPageCleanup> logger)
    : IJobHandler<DeleteRawPages>
{
    public const string JobType = "core.delete_raw_pages";

    private const int BatchSize = 100;

    public async Task HandleAsync(DeleteRawPages payload, JobContext context, CancellationToken cancellationToken)
    {
        var cutoff = time.GetUtcNow() - options.Value.RawPages;
        var runs = 0;
        var objects = 0;
        while (true)
        {
            await using var db = platformDb.Create();
            var batch = await db.SyncRuns
                .Where(r => r.StartedAt < cutoff && r.RawPagesDeletedAt == null)
                .OrderBy(r => r.StartedAt)
                .Take(BatchSize)
                .ToListAsync(cancellationToken);
            if (batch.Count == 0)
            {
                break;
            }

            foreach (var run in batch)
            {
                objects += await storage.DeleteFolderAsync($"agencies/{run.AgencyId:D}/sync/{run.Id:N}/", cancellationToken);
                run.RawPagesDeletedAt = time.GetUtcNow();
            }

            await db.SaveChangesAsync(cancellationToken);
            runs += batch.Count;
        }

        logger.LogInformation("Deleted {Objects} raw pages of {Runs} sync runs", objects, runs);
    }
}
