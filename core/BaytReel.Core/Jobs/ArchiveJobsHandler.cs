using BaytReel.Core.Data;
using Microsoft.Extensions.Options;
using Npgsql;

namespace BaytReel.Core.Jobs;

/// <summary>Payload of the daily platform job that moves finished jobs to <c>core.jobs_archive</c>.</summary>
public sealed record ArchiveJobs;

/// <summary>
/// Keeps the jobs table small: done jobs move after <see cref="JobOptions.KeepDone"/>, failed and dead
/// jobs after <see cref="JobOptions.KeepFailed"/>. A column added to <c>core.jobs</c> must also be
/// added to <c>core.jobs_archive</c> and to the column list here.
/// </summary>
public sealed class ArchiveJobsHandler(PlatformDataSource dataSource, TimeProvider time, IOptions<JobOptions> options) : IJobHandler<ArchiveJobs>
{
    public const string Type = "core.archive_jobs";

    private const string Columns =
        "id, agency_id, type, payload, status, priority, run_after, attempts, max_attempts, locked_by, locked_until, " +
        "idempotency_key, last_error, created_at, updated_at, started_at, finished_at";

    public async Task HandleAsync(ArchiveJobs payload, JobContext context, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        await using var conn = await dataSource.OpenAsync(cancellationToken);
        await using var cmd = new NpgsqlCommand($"""
            WITH moved AS (
                DELETE FROM core.jobs
                WHERE (status = 'Done' AND finished_at < @done_before)
                   OR (status IN ('Failed', 'Dead') AND finished_at < @failed_before)
                RETURNING {Columns}
            )
            INSERT INTO core.jobs_archive ({Columns}) SELECT {Columns} FROM moved
            """, conn);
        cmd.Parameters.AddWithValue("done_before", now - options.Value.KeepDone);
        cmd.Parameters.AddWithValue("failed_before", now - options.Value.KeepFailed);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }
}
