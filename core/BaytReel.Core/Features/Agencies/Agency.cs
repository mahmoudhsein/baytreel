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

    /// <summary>
    /// How many users the agency may have, set by the platform admin (architecture §4.2); null means no limit. A user
    /// past the limit can't be added, so they never get in. It may later follow the subscription.
    /// </summary>
    public int? MaxUsers { get; set; }

    /// <summary>
    /// The code people type to join this agency when they create their account (<see cref="Auth.AgencyCodes"/>). The
    /// platform admin shares it and can replace it; the old one then stops working.
    /// </summary>
    public string? SignUpCode { get; set; }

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
        builder.HasIndex(a => a.SignUpCode).IsUnique();
        builder.Property(a => a.SignUpCode).HasMaxLength(Auth.AgencyCodes.MaxLength);
        builder.Property(a => a.Status).HasConversion<string>().HasMaxLength(20);
    }
}
