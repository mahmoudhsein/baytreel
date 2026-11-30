using BaytReel.Core.Features.Agencies;
using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BaytReel.Core.Features.Members;

/// <summary>A user's role in one agency.</summary>
public class Membership : ITenantOwned
{
    public Guid AgencyId { get; set; }

    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    public MemberRole Role { get; set; }

    /// <summary>Name shown to colleagues and, for agents, to leads.</summary>
    public string? DisplayName { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public User? User { get; set; }
}

public class MembershipConfiguration : IEntityTypeConfiguration<Membership>
{
    public void Configure(EntityTypeBuilder<Membership> builder)
    {
        builder.HasKey(m => m.Id);
        builder.HasAlternateKey(m => new { m.AgencyId, m.Id });
        builder.HasIndex(m => new { m.AgencyId, m.UserId }).IsUnique();
        builder.HasIndex(m => m.UserId);
        builder.HasOne<Agency>().WithMany().HasForeignKey(m => m.AgencyId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(m => m.User).WithMany().HasForeignKey(m => m.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.Property(m => m.Role).HasConversion<string>().HasMaxLength(20);
        builder.Property(m => m.DisplayName).HasMaxLength(120);
    }
}
