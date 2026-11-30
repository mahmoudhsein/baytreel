using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BaytReel.Core.Jobs;

/// <summary>
/// One unit of background work (architecture §4.6). Rows are claimed by workers through
/// <see cref="JobRunner"/>; nothing else changes their status. Finished jobs move to
/// <c>core.jobs_archive</c> (<see cref="ArchiveJobsHandler"/>).
/// </summary>
/// <remarks>
/// Not <see cref="Tenancy.ITenantOwned"/>: platform jobs have no agency. The RLS policy still limits
/// the app role to its own agency's jobs; the queue sets <see cref="AgencyId"/> from the tenant.
/// </remarks>
public class Job
{
    public Guid Id { get; set; }

    /// <summary>The agency the job acts for (its tenant while it runs); null for platform jobs.</summary>
    public Guid? AgencyId { get; set; }

    /// <summary>Registered job type, e.g. "core.archive_jobs", "fix.check_listing".</summary>
    public required string Type { get; set; }

    /// <summary>The payload as JSON (<see cref="Common.JsonDefaults"/>).</summary>
    public required string Payload { get; set; }

    public JobStatus Status { get; set; }

    /// <summary>Lower runs first; see <see cref="JobPriority"/>.</summary>
    public int Priority { get; set; }

    public DateTimeOffset RunAfter { get; set; }

    public int Attempts { get; set; }

    public int MaxAttempts { get; set; }

    public string? LockedBy { get; set; }

    public DateTimeOffset? LockedUntil { get; set; }

    /// <summary>Unique per agency; a second enqueue with the same key returns the first job.</summary>
    public string? IdempotencyKey { get; set; }

    public string? LastError { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public DateTimeOffset? StartedAt { get; set; }

    public DateTimeOffset? FinishedAt { get; set; }
}

public enum JobStatus
{
    Queued,
    Running,
    Done,

    /// <summary>The handler reported a failure that retrying cannot fix (<see cref="PermanentJobFailureException"/>).</summary>
    Failed,

    /// <summary>All attempts used up; shown on the admin page until retried or archived.</summary>
    Dead,
}

/// <summary>Claim order. Interactive work (lead replies, Studio drafts) is never held back by bulk work.</summary>
public enum JobPriority
{
    Interactive = 10,
    Normal = 50,
    Bulk = 90,
}

public class JobConfiguration : IEntityTypeConfiguration<Job>
{
    public void Configure(EntityTypeBuilder<Job> builder)
    {
        builder.ToTable("jobs");
        builder.HasKey(j => j.Id);
        builder.Property(j => j.Type).HasMaxLength(80);
        builder.Property(j => j.Payload).HasColumnType("jsonb");
        builder.Property(j => j.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(j => j.LockedBy).HasMaxLength(200);
        builder.Property(j => j.IdempotencyKey).HasMaxLength(200);
        builder.Property(j => j.LastError).HasMaxLength(2000);

        // Claiming: queued jobs by priority, then age.
        builder.HasIndex(j => new { j.Priority, j.RunAfter })
            .HasDatabaseName("ix_jobs_queued")
            .HasFilter("status = 'Queued'");
        // The per-agency concurrency cap counts running jobs.
        builder.HasIndex(j => j.AgencyId)
            .HasDatabaseName("ix_jobs_running_agency")
            .HasFilter("status = 'Running'");
        builder.HasIndex(j => new { j.Status, j.FinishedAt });
        // Unique per agency, platform jobs (no agency) sharing one key space.
        builder.HasIndex(j => new { j.AgencyId, j.IdempotencyKey })
            .IsUnique()
            .AreNullsDistinct(false)
            .HasDatabaseName("ux_jobs_idempotency")
            .HasFilter("idempotency_key IS NOT NULL");
    }
}
