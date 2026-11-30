using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BaytReel.Core.Jobs;

/// <summary>
/// Recurring work (nightly sync, cleanups). The worker's <see cref="Scheduler"/> enqueues a job when
/// <see cref="NextRunAt"/> passes, with an idempotency key for that run, so a restart or a second
/// worker never runs a period twice.
/// </summary>
public class Schedule
{
    public Guid Id { get; set; }

    /// <summary>The agency the jobs run for; null for platform schedules.</summary>
    public Guid? AgencyId { get; set; }

    /// <summary>Unique per agency, e.g. "core.archive_jobs" or "sync.nightly".</summary>
    public required string Name { get; set; }

    public required string JobType { get; set; }

    public string Payload { get; set; } = "{}";

    public int Priority { get; set; } = (int)JobPriority.Bulk;

    public TimeSpan Interval { get; set; }

    public DateTimeOffset NextRunAt { get; set; }

    public bool Enabled { get; set; } = true;

    public DateTimeOffset? LastEnqueuedAt { get; set; }
}

public class ScheduleConfiguration : IEntityTypeConfiguration<Schedule>
{
    public void Configure(EntityTypeBuilder<Schedule> builder)
    {
        builder.ToTable("schedules");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Name).HasMaxLength(80);
        builder.Property(s => s.JobType).HasMaxLength(80);
        builder.Property(s => s.Payload).HasColumnType("jsonb");
        builder.HasIndex(s => new { s.AgencyId, s.Name }).IsUnique().AreNullsDistinct(false);
        builder.HasIndex(s => s.NextRunAt).HasFilter("enabled");
    }
}
