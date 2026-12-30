using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BaytReel.Core.Features.Admin;

/// <summary>A manually reconciled, platform-paid provider expense for one UTC billing month.
/// Missing means unknown, not zero. No agency owns or can read these rows.</summary>
public sealed class ProviderCost
{
    public required string Month { get; set; }
    public required string Provider { get; set; }
    public decimal AmountUsd { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class ProviderCostConfiguration : IEntityTypeConfiguration<ProviderCost>
{
    public void Configure(EntityTypeBuilder<ProviderCost> builder)
    {
        builder.ToTable("provider_costs");
        builder.HasKey(c => new { c.Month, c.Provider });
        builder.Property(c => c.Month).HasMaxLength(7);
        builder.Property(c => c.Provider).HasMaxLength(32);
        builder.Property(c => c.AmountUsd).HasPrecision(12, 2);
    }
}
