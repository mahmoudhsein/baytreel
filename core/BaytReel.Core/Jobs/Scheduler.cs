using BaytReel.Core.Data;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace BaytReel.Core.Jobs;

/// <summary>
/// Turns due <see cref="Schedule"/> rows into jobs. Each run's job gets the key
/// <c>schedule:{name}:{due time}</c>, so a second worker or a restart never enqueues a period twice.
/// Missed periods (the worker was down) are not caught up one by one: the next run is the first
/// period after now.
/// </summary>
public sealed class Scheduler(PlatformDataSource dataSource, JobTypeRegistry registry, TimeProvider time, IOptions<JobOptions> options, ILogger<Scheduler> logger)
{
    private sealed record Due(Guid Id, Guid? AgencyId, string Name, string JobType, string Payload, int Priority, TimeSpan Interval, DateTimeOffset NextRunAt);

    /// <returns>How many jobs were enqueued.</returns>
    public async Task<int> RunDueAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        await using var conn = await dataSource.OpenAsync(cancellationToken);
        await using var tx = await conn.BeginTransactionAsync(cancellationToken);

        var due = new List<Due>();
        await using (var select = new NpgsqlCommand("""
            SELECT id, agency_id, name, job_type, payload::text, priority, interval, next_run_at
            FROM core.schedules
            WHERE enabled AND next_run_at <= @now
            ORDER BY next_run_at
            LIMIT 500
            FOR UPDATE SKIP LOCKED
            """, conn, tx))
        {
            select.Parameters.AddWithValue("now", now);
            await using var reader = await select.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                due.Add(new Due(
                    reader.GetGuid(0),
                    reader.IsDBNull(1) ? null : reader.GetGuid(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.GetInt32(5),
                    reader.GetFieldValue<TimeSpan>(6),
                    reader.GetFieldValue<DateTimeOffset>(7)));
            }
        }

        var enqueued = 0;
        foreach (var schedule in due)
        {
            if (schedule.Interval <= TimeSpan.Zero)
            {
                logger.LogError("Schedule {Name} has no interval; skipped", schedule.Name);
                continue;
            }

            if (registry.Find(schedule.JobType) is not { } type)
            {
                // Another deployment may know it; leave the schedule as it is.
                logger.LogWarning("Schedule {Name} names unknown job type {JobType}", schedule.Name, schedule.JobType);
                continue;
            }

            await PlatformJobQueue.InsertAsync(
                conn,
                schedule.AgencyId,
                schedule.JobType,
                schedule.Payload,
                schedule.Priority,
                type.MaxAttempts ?? options.Value.DefaultMaxAttempts,
                now,
                $"schedule:{schedule.Name}:{schedule.NextRunAt.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}",
                now,
                cancellationToken);
            enqueued++;

            await using var update = new NpgsqlCommand(
                "UPDATE core.schedules SET next_run_at = @next, last_enqueued_at = @now WHERE id = @id", conn, tx);
            update.Parameters.AddWithValue("next", NextRun(schedule.NextRunAt, schedule.Interval, now));
            update.Parameters.AddWithValue("now", now);
            update.Parameters.AddWithValue("id", schedule.Id);
            await update.ExecuteNonQueryAsync(cancellationToken);
        }

        await tx.CommitAsync(cancellationToken);
        return enqueued;
    }

    /// <summary>The first time after <paramref name="now"/> on the schedule's grid.</summary>
    public static DateTimeOffset NextRun(DateTimeOffset due, TimeSpan interval, DateTimeOffset now)
    {
        var periods = Math.Floor((now - due) / interval) + 1;
        return due + (interval * Math.Max(1, periods));
    }
}
