using BaytReel.Core.Common;
using BaytReel.Core.Tenancy;
using BaytReel.Fix.Report;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BaytReel.Fix.Engagements;

/// <summary>
/// A Fix cleanup the agency agreed to (architecture §5, step 1): its scope and price, set by a platform admin from the
/// quote. At most one is open per agency. Closing keeps a copy of the summary report as it stood.
/// </summary>
public class FixEngagement : ITenantOwned
{
    public Guid AgencyId { get; set; }

    public Guid Id { get; set; }

    public EngagementStatus Status { get; set; } = EngagementStatus.Agreed;

    /// <summary>What the cleanup covers, in the admin's words ("Full cleanup", "Sale listings only").</summary>
    public required string Scope { get; set; }

    /// <summary>Active listings when it was agreed.</summary>
    public int Listings { get; set; }

    /// <summary>What the price table said, in whole USD.</summary>
    public int QuotedPriceUsd { get; set; }

    /// <summary>The price agreed with the agency, in whole USD.</summary>
    public int AgreedPriceUsd { get; set; }

    /// <summary>The price includes one more run after the agency applies the fixes (§12, open question 7).</summary>
    public bool IncludesReRun { get; set; }

    public string? Notes { get; set; }

    public Guid CreatedByUserId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? ClosedAt { get; set; }

    public Guid? ClosedByUserId { get; set; }

    /// <summary>The summary report when it closed (jsonb); null while open or when cancelled.</summary>
    public FixReport? ClosingReport { get; set; }
}

public enum EngagementStatus
{
    /// <summary>Price and scope agreed; the cleanup is under way.</summary>
    Agreed,

    /// <summary>Done; the closing report is kept.</summary>
    Closed,

    /// <summary>Called off before it was done.</summary>
    Cancelled,
}

public class FixEngagementConfiguration : IEntityTypeConfiguration<FixEngagement>
{
    public void Configure(EntityTypeBuilder<FixEngagement> builder)
    {
        builder.ToTable("engagements");
        builder.HasKey(e => e.Id);
        builder.HasAlternateKey(e => new { e.AgencyId, e.Id });
        // One open engagement per agency.
        builder.HasIndex(e => e.AgencyId).IsUnique().HasFilter("status = 'Agreed'");
        builder.Property(e => e.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(e => e.Scope).HasMaxLength(EngagementRules.MaxScopeLength);
        builder.Property(e => e.Notes).HasMaxLength(EngagementRules.MaxNotesLength);
        builder.Property(e => e.ClosingReport).HasColumnType("jsonb").HasConversion(
            v => v == null ? null : System.Text.Json.JsonSerializer.Serialize(v, JsonDefaults.Options),
            v => v == null ? null : System.Text.Json.JsonSerializer.Deserialize<FixReport>(v, JsonDefaults.Options));
    }
}
