using BaytReel.Core.Products;
using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BaytReel.Core.Ai;

/// <summary>
/// The AI call ledger (architecture §4.7): one row per model call or refused attempt, with no prompt
/// or answer content. The basis for budgets and for knowing what each feature costs.
/// </summary>
public class AiCall : ITenantOwned
{
    public Guid AgencyId { get; set; }

    public Guid Id { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public Product? Product { get; set; }

    public required string Task { get; set; }

    public required string PromptVersion { get; set; }

    public required string Provider { get; set; }

    /// <summary>The model that served the call, or the requested one when there was no answer.</summary>
    public required string Model { get; set; }

    public bool Batch { get; set; }

    public AiUrgency Urgency { get; set; }

    public long InputTokens { get; set; }

    public long OutputTokens { get; set; }

    public long CacheReadTokens { get; set; }

    public long CacheWriteTokens { get; set; }

    public int DurationMs { get; set; }

    /// <summary>Checked against the budget before the call.</summary>
    public decimal EstimatedCostUsd { get; set; }

    public decimal CostUsd { get; set; }

    public AiCallOutcome Outcome { get; set; }

    public string? ErrorCode { get; set; }

    public string? RelatedType { get; set; }

    public string? RelatedId { get; set; }

    public Guid? JobId { get; set; }
}

public enum AiCallOutcome
{
    Ok,
    Failed,
    BudgetExceeded,
}

public class AiCallConfiguration : IEntityTypeConfiguration<AiCall>
{
    public void Configure(EntityTypeBuilder<AiCall> builder)
    {
        builder.ToTable("ai_calls");
        builder.HasKey(c => c.Id);
        builder.HasIndex(c => new { c.AgencyId, c.CreatedAt });
        builder.Property(c => c.Product).HasConversion<string>().HasMaxLength(20);
        builder.Property(c => c.Task).HasMaxLength(80);
        builder.Property(c => c.PromptVersion).HasMaxLength(40);
        builder.Property(c => c.Provider).HasMaxLength(40);
        builder.Property(c => c.Model).HasMaxLength(80);
        builder.Property(c => c.Urgency).HasConversion<string>().HasMaxLength(20);
        builder.Property(c => c.EstimatedCostUsd).HasPrecision(12, 6);
        builder.Property(c => c.CostUsd).HasPrecision(12, 6);
        builder.Property(c => c.Outcome).HasConversion<string>().HasMaxLength(20);
        builder.Property(c => c.ErrorCode).HasMaxLength(40);
        builder.Property(c => c.RelatedType).HasMaxLength(40);
        builder.Property(c => c.RelatedId).HasMaxLength(80);
    }
}
