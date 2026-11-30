using System.Text.Json;
using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BaytReel.Core.Audit;

/// <summary>
/// One approval, edit, rejection, export, setting change or admin action: who, when, what,
/// before and after. Rows are only ever inserted.
/// </summary>
public class AuditEntry : ITenantOwned
{
    public Guid AgencyId { get; set; }

    public Guid Id { get; set; }

    public DateTimeOffset At { get; set; }

    /// <summary>The user who acted; null for system actions.</summary>
    public Guid? ActorUserId { get; set; }

    /// <summary>True when a platform admin acted (support, setup).</summary>
    public bool ByPlatformAdmin { get; set; }

    /// <summary>Dotted action name, e.g. "agency.profile_updated", "member.added".</summary>
    public required string Action { get; set; }

    public string? EntityType { get; set; }

    public string? EntityId { get; set; }

    public JsonDocument? Before { get; set; }

    public JsonDocument? After { get; set; }

    public string? Reason { get; set; }
}

public class AuditEntryConfiguration : IEntityTypeConfiguration<AuditEntry>
{
    public void Configure(EntityTypeBuilder<AuditEntry> builder)
    {
        builder.ToTable("audit_log");
        builder.HasKey(a => a.Id);
        builder.HasIndex(a => new { a.AgencyId, a.At });
        builder.Property(a => a.Action).HasMaxLength(80);
        builder.Property(a => a.EntityType).HasMaxLength(80);
        builder.Property(a => a.EntityId).HasMaxLength(80);
        builder.Property(a => a.Reason).HasMaxLength(500);
    }
}
