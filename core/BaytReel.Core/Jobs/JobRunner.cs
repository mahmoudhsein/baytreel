using BaytReel.Core.Data;
using BaytReel.Core.Tenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace BaytReel.Core.Jobs;

/// <summary>
/// Claims and runs jobs (architecture §4.6). Claiming uses <c>FOR UPDATE SKIP LOCKED</c> so workers
/// never take the same job; a claimed job holds a lease the runner renews while the handler works,
/// and an expired lease (the worker died) puts the job back in the queue. All statements use the
/// injected clock, so tests control time.
/// </summary>
public sealed class JobRunner(
    PlatformDataSource dataSource,
    IServiceScopeFactory scopeFactory,
    JobTypeRegistry registry,
    TimeProvider time,
    IOptions<JobOptions> options,
    ILogger<JobRunner> logger)
{
    private sealed record Claimed(Guid Id, Guid? AgencyId, string Type, string Payload, int Attempts, int MaxAttempts);

    /// <summary>Claims one job this process has a handler for and runs it.</summary>
    /// <returns>False when no job was ready.</returns>
    public async Task<bool> RunOnceAsync(string workerId, CancellationToken cancellationToken)
    {
        var job = await ClaimAsync(workerId, cancellationToken);
        if (job is null)
        {
            return false;
        }

        await RunAsync(job, workerId, cancellationToken);
        return true;
    }

    private async Task<Claimed?> ClaimAsync(string workerId, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var now = time.GetUtcNow();
        await using var conn = await dataSource.OpenAsync(cancellationToken);
        // The per-agency cap is soft: two workers claiming at the same moment can both pass it.
        await using var cmd = new NpgsqlCommand($"""
            WITH running AS (
                SELECT agency_id, count(*) AS n FROM core.jobs
                WHERE status = 'Running' AND agency_id IS NOT NULL AND priority > @interactive
                GROUP BY agency_id
            ), next AS (
                SELECT j.id FROM core.jobs j
                LEFT JOIN running r ON r.agency_id = j.agency_id
                WHERE j.status = 'Queued' AND j.run_after <= @now AND j.type = ANY(@types)
                  AND (j.agency_id IS NULL OR j.priority <= @interactive OR coalesce(r.n, 0) < @cap)
                ORDER BY j.priority, j.run_after
                LIMIT 1
                FOR UPDATE OF j SKIP LOCKED
            )
            UPDATE core.jobs j
            SET status = 'Running', attempts = j.attempts + 1, locked_by = @worker, locked_until = @lease_until,
                started_at = @now, updated_at = @now
            FROM next WHERE j.id = next.id
            RETURNING j.id, j.agency_id, j.type, j.payload::text, j.attempts, j.max_attempts
            """, conn);
        cmd.Parameters.AddWithValue("interactive", (int)JobPriority.Interactive);
        cmd.Parameters.AddWithValue("now", now);
        cmd.Parameters.AddWithValue("types", registry.Names.ToArray());
        cmd.Parameters.AddWithValue("cap", settings.PerAgencyConcurrency);
        cmd.Parameters.AddWithValue("worker", workerId);
        cmd.Parameters.AddWithValue("lease_until", now + settings.Lease);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return new Claimed(
            reader.GetGuid(0),
            reader.IsDBNull(1) ? null : reader.GetGuid(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetInt32(4),
            reader.GetInt32(5));
    }

    private async Task RunAsync(Claimed job, string workerId, CancellationToken stopping)
    {
        var context = new JobContext(job.Id, job.Type, job.AgencyId, job.Attempts, job.MaxAttempts);
        using var renewing = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        var renewal = RenewLeaseAsync(job.Id, workerId, renewing.Token);
        try
        {
            var type = registry.Find(job.Type)
                ?? throw new PermanentJobFailureException($"No handler for job type {job.Type}.");
            await using var scope = scopeFactory.CreateAsyncScope();
            if (job.AgencyId is { } agencyId)
            {
                scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(agencyId);
            }

            ((JobContextAccessor)scope.ServiceProvider.GetRequiredService<IJobContextAccessor>()).Current = context;
            await type.Invoke(scope.ServiceProvider, job.Payload, context, stopping);
            await FinishAsync(job, workerId, JobStatus.Done, error: null, runAfter: null);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            // Shutting down: give the job back without counting the attempt.
            await ReleaseAsync(job, workerId);
        }
        catch (PermanentJobFailureException ex)
        {
            logger.LogWarning(ex, "Job {JobId} ({JobType}) failed permanently", job.Id, job.Type);
            await FinishAsync(job, workerId, JobStatus.Failed, Describe(ex), runAfter: null);
        }
        catch (Exception ex)
        {
            if (job.Attempts >= job.MaxAttempts)
            {
                logger.LogError(ex, "Job {JobId} ({JobType}) is dead after {Attempts} attempts", job.Id, job.Type, job.Attempts);
                await FinishAsync(job, workerId, JobStatus.Dead, Describe(ex), runAfter: null);
            }
            else
            {
                var retryAt = time.GetUtcNow() + RetryDelay(job.Attempts, options.Value);
                logger.LogWarning(ex, "Job {JobId} ({JobType}) attempt {Attempt} failed; retrying at {RetryAt}", job.Id, job.Type, job.Attempts, retryAt);
                await FinishAsync(job, workerId, JobStatus.Queued, Describe(ex), retryAt);
            }
        }
        finally
        {
            await renewing.CancelAsync();
            await renewal;
        }
    }

    /// <summary>Exponential backoff with ±20% jitter, so failed jobs don't retry in lockstep.</summary>
    public static TimeSpan RetryDelay(int attempt, JobOptions settings, Random? random = null)
    {
        var exponential = settings.RetryBaseDelay * Math.Pow(2, Math.Max(0, attempt - 1));
        var capped = exponential < settings.MaxRetryDelay ? exponential : settings.MaxRetryDelay;
        var jitter = 0.8 + ((random ?? Random.Shared).NextDouble() * 0.4);
        return capped * jitter;
    }

    private static string Describe(Exception ex)
    {
        var text = $"{ex.GetType().Name}: {ex.Message}";
        return text.Length <= 2000 ? text : text[..2000];
    }

    private async Task RenewLeaseAsync(Guid jobId, string workerId, CancellationToken cancellationToken)
    {
        var lease = options.Value.Lease;
        try
        {
            while (true)
            {
                await Task.Delay(lease / 3, time, cancellationToken);
                await using var conn = await dataSource.OpenAsync(cancellationToken);
                await using var cmd = new NpgsqlCommand(
                    "UPDATE core.jobs SET locked_until = @until WHERE id = @id AND locked_by = @worker AND status = 'Running'", conn);
                cmd.Parameters.AddWithValue("until", time.GetUtcNow() + lease);
                cmd.Parameters.AddWithValue("id", jobId);
                cmd.Parameters.AddWithValue("worker", workerId);
                await cmd.ExecuteNonQueryAsync(cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            // The lease may expire and the job run again elsewhere; handlers are idempotent.
            logger.LogWarning(ex, "Renewing the lease of job {JobId} failed", jobId);
        }
    }

    private async Task FinishAsync(Claimed job, string workerId, JobStatus status, string? error, DateTimeOffset? runAfter)
    {
        var now = time.GetUtcNow();
        // Not the caller's token: the outcome must be recorded even while the worker shuts down.
        await using var conn = await dataSource.OpenAsync(CancellationToken.None);
        await using var cmd = new NpgsqlCommand("""
            UPDATE core.jobs
            SET status = @status, last_error = @error, locked_by = NULL, locked_until = NULL,
                run_after = coalesce(@run_after, run_after),
                finished_at = CASE WHEN @status = 'Queued' THEN NULL ELSE @now END,
                updated_at = @now
            WHERE id = @id AND locked_by = @worker
            """, conn);
        cmd.Parameters.AddWithValue("status", JobSql.Status(status));
        cmd.Parameters.AddWithValue("error", NpgsqlTypes.NpgsqlDbType.Varchar, (object?)error ?? DBNull.Value);
        cmd.Parameters.AddWithValue("run_after", NpgsqlTypes.NpgsqlDbType.TimestampTz, (object?)runAfter ?? DBNull.Value);
        cmd.Parameters.AddWithValue("now", now);
        cmd.Parameters.AddWithValue("id", job.Id);
        cmd.Parameters.AddWithValue("worker", workerId);
        if (await cmd.ExecuteNonQueryAsync(CancellationToken.None) == 0)
        {
            logger.LogWarning("Job {JobId} was reclaimed before it finished; its result was not recorded", job.Id);
        }
    }

    private async Task ReleaseAsync(Claimed job, string workerId)
    {
        await using var conn = await dataSource.OpenAsync(CancellationToken.None);
        await using var cmd = new NpgsqlCommand("""
            UPDATE core.jobs
            SET status = 'Queued', attempts = attempts - 1, locked_by = NULL, locked_until = NULL, updated_at = @now
            WHERE id = @id AND locked_by = @worker
            """, conn);
        cmd.Parameters.AddWithValue("now", time.GetUtcNow());
        cmd.Parameters.AddWithValue("id", job.Id);
        cmd.Parameters.AddWithValue("worker", workerId);
        await cmd.ExecuteNonQueryAsync(CancellationToken.None);
    }

    /// <summary>Puts jobs whose lease expired back in the queue, or marks them dead when out of attempts.</summary>
    /// <returns>How many jobs were reclaimed.</returns>
    public async Task<int> ReclaimExpiredAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        await using var conn = await dataSource.OpenAsync(cancellationToken);
        await using var cmd = new NpgsqlCommand("""
            UPDATE core.jobs
            SET status = CASE WHEN attempts >= max_attempts THEN 'Dead' ELSE 'Queued' END,
                finished_at = CASE WHEN attempts >= max_attempts THEN @now ELSE NULL END,
                last_error = 'The lease expired: the worker stopped or lost its connection.',
                locked_by = NULL, locked_until = NULL, run_after = @now, updated_at = @now
            WHERE status = 'Running' AND locked_until < @now
            """, conn);
        cmd.Parameters.AddWithValue("now", now);
        var count = await cmd.ExecuteNonQueryAsync(cancellationToken);
        if (count > 0)
        {
            logger.LogWarning("Reclaimed {Count} jobs with expired leases", count);
        }

        return count;
    }
}
