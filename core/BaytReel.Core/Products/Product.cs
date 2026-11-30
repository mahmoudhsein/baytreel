using System.Text.Json;
using BaytReel.Core.Common;
using BaytReel.Core.Features.Agencies;
using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BaytReel.Core.Products;

public enum Product
{
    Fix,
    Studio,
    Assistant,
}

/// <summary>Keys of <see cref="AgencyProduct.Limits"/>.</summary>
public static class ProductLimits
{
    /// <summary>Monthly AI budget in USD for the product's calls (architecture §4.7).</summary>
    public const string AiBudgetUsd = "ai_budget_usd";
}

/// <summary>Which products an agency has, on which plan and with which limits (architecture §4.3).</summary>
public class AgencyProduct : ITenantOwned
{
    public Guid AgencyId { get; set; }

    public Product Product { get; set; }

    public bool Enabled { get; set; }

    public string Plan { get; set; } = "pilot";

    /// <summary>Overrides of the plan's default limits, e.g. {"ai_budget_usd": 50}.</summary>
    public Dictionary<string, decimal> Limits { get; set; } = [];

    public DateTimeOffset? StartsAt { get; set; }

    public DateTimeOffset? EndsAt { get; set; }

    public bool IsActiveAt(DateTimeOffset now) =>
        Enabled && (StartsAt is null || StartsAt <= now) && (EndsAt is null || now < EndsAt);
}

public class AgencyProductConfiguration : IEntityTypeConfiguration<AgencyProduct>
{
    public void Configure(EntityTypeBuilder<AgencyProduct> builder)
    {
        builder.HasKey(p => new { p.AgencyId, p.Product });
        builder.HasOne<Agency>().WithMany().HasForeignKey(p => p.AgencyId).OnDelete(DeleteBehavior.Cascade);
        builder.Property(p => p.Product).HasConversion<string>().HasMaxLength(20);
        builder.Property(p => p.Plan).HasMaxLength(40);
        builder.Property(p => p.Limits)
            .HasColumnType("jsonb")
            .HasConversion(
                v => JsonSerializer.Serialize(v, JsonDefaults.Options),
                v => JsonSerializer.Deserialize<Dictionary<string, decimal>>(v, JsonDefaults.Options) ?? new(),
                new ValueComparer<Dictionary<string, decimal>>(
                    (a, b) => a!.Count == b!.Count && !a.Except(b).Any(),
                    v => v.Aggregate(0, (h, kv) => HashCode.Combine(h, kv.Key, kv.Value)),
                    v => new Dictionary<string, decimal>(v)));
    }
}
