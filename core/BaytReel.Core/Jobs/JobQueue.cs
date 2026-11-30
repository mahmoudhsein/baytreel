using System.Text.Json;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace BaytReel.Core.Jobs;

public sealed record EnqueueOptions
{
    /// <summary>
    /// Set it for scheduled or webhook-triggered work: a second enqueue with the same key (in the same
    /// agency) returns the existing job instead of adding one.
    /// </summary>
    public string? IdempotencyKey { get; init; }

    /// <summary>Not before this time; now when null.</summary>
    public DateTimeOffset? RunAfter { get; init; }

    /// <summary>Overrides the job type's default priority.</summary>
    public JobPriority? Priority { get; init; }
}

/// <summary>Adds jobs for the current tenant (request or job). The job runs with that agency as its tenant.</summary>
public interface IJobQueue
{
    /// <returns>The new job's id, or the existing job's id when the idempotency key was already used.</returns>
    Task<Guid> EnqueueAsync<TPayload>(TPayload payload, EnqueueOptions? options = null, CancellationToken cancellationToken = default);
}

/// <summary>Adds jobs for any agency, or platform jobs (no agency). Platform code only (scheduler, admin).</summary>
public interface IPlatformJobQueue
{
    Task<Guid> EnqueueAsync<TPayload>(Guid? agencyId, TPayload payload, EnqueueOptions? options = null, CancellationToken cancellationToken = default);
}

internal static class JobSql
{
    public const string Channel = "baytreel_jobs";

    public static string Status(JobStatus status) => status.ToString();
}

/// <summary>
/// Inserts through the scoped app-role context, so RLS checks the agency and the insert joins any
/// transaction the caller has open (the job only exists if the caller's changes commit).
/// </summary>
internal sealed class JobQueue(
    CoreDbContext db,
    ITenantContext tenant,
    JobTypeRegistry registry,
    TimeProvider time,
    IOptions<JobOptions> jobOptions) : IJobQueue
{
    public async Task<Guid> EnqueueAsync<TPayload>(TPayload payload, EnqueueOptions? options = null, CancellationToken cancellationToken = default)
    {
        var agencyId = tenant.AgencyId
            ?? throw new InvalidOperationException("Enqueuing a job needs a tenant. Platform code uses IPlatformJobQueue.");
        var type = registry.For<TPayload>();
        options ??= new EnqueueOptions();
        var now = time.GetUtcNow();
        var json = JsonSerializer.Serialize(payload, JsonDefaults.Options);
        var priority = (int)(options.Priority ?? type.Priority);
        var maxAttempts = type.MaxAttempts ?? jobOptions.Value.DefaultMaxAttempts;
        var runAfter = options.RunAfter ?? now;
        var queued = JobSql.Status(JobStatus.Queued);

        var inserted = await db.Database.SqlQuery<Guid>($"""
            INSERT INTO core.jobs (id, agency_id, type, payload, status, priority, run_after, attempts, max_attempts, idempotency_key, created_at, updated_at)
            VALUES ({Guid.CreateVersion7()}, {agencyId}, {type.Name}, {json}::jsonb, {queued}, {priority}, {runAfter}, 0, {maxAttempts}, {options.IdempotencyKey}, {now}, {now})
            ON CONFLICT (agency_id, idempotency_key) WHERE idempotency_key IS NOT NULL DO NOTHING
            RETURNING id AS "Value"
            """).ToListAsync(cancellationToken);
        if (inserted.Count == 1)
        {
            // Delivered when the caller's transaction commits; idle workers wake up.
            await db.Database.ExecuteSqlAsync($"SELECT pg_notify({JobSql.Channel}, '')", cancellationToken);
            return inserted[0];
        }

        return await db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM core.jobs WHERE agency_id = {agencyId} AND idempotency_key = {options.IdempotencyKey}
            """).SingleAsync(cancellationToken);
    }
}

internal sealed class PlatformJobQueue(
    PlatformDataSource dataSource,
    JobTypeRegistry registry,
    TimeProvider time,
    IOptions<JobOptions> jobOptions) : IPlatformJobQueue
{
    public async Task<Guid> EnqueueAsync<TPayload>(Guid? agencyId, TPayload payload, EnqueueOptions? options = null, CancellationToken cancellationToken = default)
    {
        var type = registry.For<TPayload>();
        options ??= new EnqueueOptions();
        await using var conn = await dataSource.OpenAsync(cancellationToken);
        return await InsertAsync(
            conn,
            agencyId,
            type.Name,
            JsonSerializer.Serialize(payload, JsonDefaults.Options),
            (int)(options.Priority ?? type.Priority),
            type.MaxAttempts ?? jobOptions.Value.DefaultMaxAttempts,
            options.RunAfter ?? time.GetUtcNow(),
            options.IdempotencyKey,
            time.GetUtcNow(),
            cancellationToken);
    }

    /// <summary>Shared with the scheduler, which inserts inside its own transaction.</summary>
    internal static async Task<Guid> InsertAsync(
        NpgsqlConnection conn,
        Guid? agencyId,
        string type,
        string payloadJson,
        int priority,
        int maxAttempts,
        DateTimeOffset runAfter,
        string? idempotencyKey,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var cmd = new NpgsqlCommand("""
            WITH inserted AS (
                INSERT INTO core.jobs (id, agency_id, type, payload, status, priority, run_after, attempts, max_attempts, idempotency_key, created_at, updated_at)
                VALUES (@id, @agency, @type, @payload::jsonb, @status, @priority, @run_after, 0, @max_attempts, @key, @now, @now)
                ON CONFLICT (agency_id, idempotency_key) WHERE idempotency_key IS NOT NULL DO NOTHING
                RETURNING id
            ), notified AS (
                SELECT pg_notify(@channel, '') FROM inserted
            )
            SELECT id FROM inserted, notified
            UNION ALL
            SELECT id FROM core.jobs
            WHERE NOT EXISTS (SELECT 1 FROM inserted) AND agency_id IS NOT DISTINCT FROM @agency AND idempotency_key = @key
            """, conn);
        cmd.Parameters.AddWithValue("id", Guid.CreateVersion7());
        cmd.Parameters.AddWithValue("agency", NpgsqlTypes.NpgsqlDbType.Uuid, (object?)agencyId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("type", type);
        cmd.Parameters.AddWithValue("payload", payloadJson);
        cmd.Parameters.AddWithValue("status", JobSql.Status(JobStatus.Queued));
        cmd.Parameters.AddWithValue("priority", priority);
        cmd.Parameters.AddWithValue("run_after", runAfter);
        cmd.Parameters.AddWithValue("max_attempts", maxAttempts);
        cmd.Parameters.AddWithValue("key", NpgsqlTypes.NpgsqlDbType.Varchar, (object?)idempotencyKey ?? DBNull.Value);
        cmd.Parameters.AddWithValue("now", now);
        cmd.Parameters.AddWithValue("channel", JobSql.Channel);
        if (await cmd.ExecuteScalarAsync(cancellationToken) is Guid id)
        {
            return id;
        }

        // A concurrent insert with the same key committed after this statement's snapshot.
        await using var find = new NpgsqlCommand(
            "SELECT id FROM core.jobs WHERE agency_id IS NOT DISTINCT FROM @agency AND idempotency_key = @key", conn);
        find.Parameters.AddWithValue("agency", NpgsqlTypes.NpgsqlDbType.Uuid, (object?)agencyId ?? DBNull.Value);
        find.Parameters.AddWithValue("key", NpgsqlTypes.NpgsqlDbType.Varchar, (object?)idempotencyKey ?? DBNull.Value);
        return (Guid)(await find.ExecuteScalarAsync(cancellationToken))!;
    }
}
