using BaytReel.Core.Listings;
using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BaytReel.Core.Sources;

/// <summary>One sync of one source: what it found, what failed, and whether it counts as complete (architecture §4.5).</summary>
public class SyncRun : ITenantOwned
{
    public Guid AgencyId { get; set; }

    public Guid Id { get; set; }

    public Guid SourceId { get; set; }

    public Guid? JobId { get; set; }

    public DateTimeOffset StartedAt { get; set; }

    public DateTimeOffset? FinishedAt { get; set; }

    public SyncRunStatus Status { get; set; } = SyncRunStatus.Running;

    public int Found { get; set; }

    public int Created { get; set; }

    public int Updated { get; set; }

    public int Unchanged { get; set; }

    public int FailedPages { get; set; }

    /// <summary>Values the vertical rejected, summed over all listings.</summary>
    public int MappingProblems { get; set; }

    /// <summary>Listings without each key field (price, title, ref, ...).</summary>
    public Dictionary<string, int> MissingFields { get; set; } = [];

    /// <summary>The first failed pages with their error codes ("url code").</summary>
    public List<string> FailedUrls { get; set; } = [];

    /// <summary>Why the run isn't complete: "fatal:robots_unavailable", "failed_pages", "count_out_of_band", "layout_changed".</summary>
    public List<string> IncompleteReasons { get; set; } = [];

    /// <summary>Key-field extraction dropped sharply compared with the previous complete run.</summary>
    public bool LayoutChanged { get; set; }

    public int MarkedPossiblyRemoved { get; set; }

    public int MarkedRemoved { get; set; }

    /// <summary>When <see cref="RawPageCleanup"/> deleted this run's stored pages (30 days after the run).</summary>
    public DateTimeOffset? RawPagesDeletedAt { get; set; }
}

public enum SyncRunStatus
{
    Running,

    /// <summary>Passed the completeness checks; counts toward removals.</summary>
    Complete,

    /// <summary>Updated what it saw and changed nothing else.</summary>
    Incomplete,
}

public class SyncRunConfiguration : IEntityTypeConfiguration<SyncRun>
{
    public void Configure(EntityTypeBuilder<SyncRun> builder)
    {
        builder.ToTable("sync_runs");
        builder.HasKey(r => r.Id);
        builder.HasIndex(r => new { r.AgencyId, r.SourceId, r.StartedAt });
        builder.Property(r => r.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(r => r.MissingFields).AsJsonb();
        builder.HasOne<Listings.ListingSource>().WithMany().HasForeignKey(r => new { r.AgencyId, r.SourceId })
            .HasPrincipalKey(s => new { s.AgencyId, s.Id }).OnDelete(DeleteBehavior.Cascade);
    }
}
