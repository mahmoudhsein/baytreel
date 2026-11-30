using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BaytReel.Core.Features.Agencies;

/// <summary>The tenant. Its RLS policy shows it to its members and to the current tenant.</summary>
public class Agency
{
    public Guid Id { get; set; }

    /// <summary>Lowercase a–z, 0–9 and hyphens; used in inbound addresses and links.</summary>
    public required string Slug { get; set; }

    public required string Name { get; set; }

    public AgencyStatus Status { get; set; } = AgencyStatus.Active;

    public DateTimeOffset CreatedAt { get; set; }
}

public enum AgencyStatus
{
    Active,
    Suspended,
}

public class AgencyConfiguration : IEntityTypeConfiguration<Agency>
{
    public void Configure(EntityTypeBuilder<Agency> builder)
    {
        builder.HasIndex(a => a.Slug).IsUnique();
        builder.Property(a => a.Slug).HasMaxLength(40);
        builder.Property(a => a.Name).HasMaxLength(120);
        builder.Property(a => a.Status).HasConversion<string>().HasMaxLength(20);
    }
}
