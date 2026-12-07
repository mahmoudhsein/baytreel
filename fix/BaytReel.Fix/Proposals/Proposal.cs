using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BaytReel.Fix.Proposals;

/// <summary>
/// A reviewer's decision on one finding (architecture §5, "Proposed fixes"): approve the suggested
/// value, approve an edited one, or reject. Nothing changes the listing; approved proposals are what
/// the export hands the agency, and the next sync verifies them.
/// </summary>
public class Proposal : ITenantOwned
{
    public Guid AgencyId { get; set; }

    public Guid Id { get; set; }

    /// <summary>The core finding decided on; one proposal per finding.</summary>
    public Guid FindingId { get; set; }

    public Guid ListingId { get; set; }

    /// <summary>The listing field it changes, copied from the finding; null for findings about the whole listing.</summary>
    public string? Field { get; set; }

    public string? OldValue { get; set; }

    /// <summary>The value the agency should publish: the suggestion (approved) or the reviewer's (edited); null when rejected or none.</summary>
    public string? NewValue { get; set; }

    public ProposalStatus Status { get; set; }

    /// <summary>The reviewer's note, mostly for a rejection.</summary>
    public string? Reason { get; set; }

    /// <summary>Set when a bulk approval made it, so that approval can be undone as a whole.</summary>
    public Guid? BatchId { get; set; }

    /// <summary>The export that carried it to the agency; an exported decision can no longer be undone.</summary>
    public Guid? ExportId { get; set; }

    /// <summary>What the latest sync after its export found on the agency's site (architecture §5, step 6); null until then.</summary>
    public LiveCheck? LiveCheck { get; set; }

    /// <summary>When a sync first found the fix live; cleared if a later sync no longer does.</summary>
    public DateTimeOffset? AppliedAt { get; set; }

    /// <summary>When a sync last checked it.</summary>
    public DateTimeOffset? VerifiedAt { get; set; }

    public Guid DecidedByUserId { get; set; }

    public DateTimeOffset DecidedAt { get; set; }
}

public enum ProposalStatus
{
    Approved,
    Edited,
    Rejected,
}

/// <summary>Whether an exported fix shows on the agency's site, as the last sync read it.</summary>
public enum LiveCheck
{
    /// <summary>The listing now has the approved value (or, for a removal, is gone from the site).</summary>
    Live,

    /// <summary>The listing still shows something else.</summary>
    NotLive,

    /// <summary>Nothing a sync can compare: a decision about the whole listing, photos, or a listing BaytReel no longer has.</summary>
    CannotCheck,
}

public class ProposalConfiguration : IEntityTypeConfiguration<Proposal>
{
    public void Configure(EntityTypeBuilder<Proposal> builder)
    {
        builder.HasKey(p => p.Id);
        builder.HasAlternateKey(p => new { p.AgencyId, p.Id });
        builder.HasIndex(p => new { p.AgencyId, p.FindingId }).IsUnique();
        builder.HasIndex(p => new { p.AgencyId, p.ListingId });
        builder.HasIndex(p => new { p.AgencyId, p.BatchId });
        builder.HasIndex(p => new { p.AgencyId, p.ExportId });
        builder.Property(p => p.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(p => p.LiveCheck).HasConversion<string>().HasMaxLength(20);
        builder.Property(p => p.Field).HasMaxLength(100);
        builder.Property(p => p.Reason).HasMaxLength(500);
    }
}
