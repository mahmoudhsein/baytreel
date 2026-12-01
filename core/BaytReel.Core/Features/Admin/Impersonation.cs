using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BaytReel.Core.Features.Admin;

/// <summary>
/// A platform admin viewing an agency for support (architecture §9): reason required, read-only,
/// time-limited, every request in the agency's audit log. Platform table.
/// </summary>
public class Impersonation
{
    public Guid Id { get; set; }

    public Guid AdminUserId { get; set; }

    public Guid AgencyId { get; set; }

    public required string Reason { get; set; }

    public DateTimeOffset StartedAt { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset? EndedAt { get; set; }
}

public sealed class ImpersonationOptions
{
    public const string SectionName = "Impersonation";

    public TimeSpan Lifetime { get; set; } = TimeSpan.FromHours(1);
}

public class ImpersonationConfiguration : IEntityTypeConfiguration<Impersonation>
{
    public void Configure(EntityTypeBuilder<Impersonation> builder)
    {
        builder.HasKey(i => i.Id);
        builder.HasIndex(i => new { i.AdminUserId, i.EndedAt });
        builder.Property(i => i.Reason).HasMaxLength(500);
        builder.HasOne<Members.User>().WithMany().HasForeignKey(i => i.AdminUserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Agencies.Agency>().WithMany().HasForeignKey(i => i.AgencyId).OnDelete(DeleteBehavior.Cascade);
    }
}
