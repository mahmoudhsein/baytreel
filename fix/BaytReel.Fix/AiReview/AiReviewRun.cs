using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BaytReel.Fix.AiReview;

/// <summary>
/// One AI review of the agency's active listings (architecture §4.8, check 2; §5 run): sent as one batch,
/// collected when the batch ends, stored as findings a person reviews.
/// </summary>
public class AiReviewRun : ITenantOwned
{
    public Guid AgencyId { get; set; }

    public Guid Id { get; set; }

    public AiReviewStatus Status { get; set; }

    /// <summary>Review at most this many listings (a sample); null for all.</summary>
    public int? Limit { get; set; }

    /// <summary>Listings sent to the AI.</summary>
    public int Listings { get; set; }

    /// <summary>Listings left out because they were already reviewed unchanged with this prompt.</summary>
    public int Unchanged { get; set; }

    /// <summary>Findings raised (new) when the results came in.</summary>
    public int Raised { get; set; }

    /// <summary>Listings the AI gave no usable answer for.</summary>
    public int Failed { get; set; }

    /// <summary>The provider's batch id.</summary>
    public string? BatchId { get; set; }

    /// <summary>Why the run failed ("ai_budget_exceeded", "ai_unavailable", "batch_expired").</summary>
    public string? Error { get; set; }

    public Guid RequestedByUserId { get; set; }

    public DateTimeOffset RequestedAt { get; set; }

    public DateTimeOffset? SubmittedAt { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }
}

public enum AiReviewStatus
{
    /// <summary>Waiting for the worker to pick the listings and send them.</summary>
    Queued,

    /// <summary>Sent; the AI answers within hours.</summary>
    Submitted,

    Done,
    Failed,
}

/// <summary>A listing's last AI review: an unchanged listing isn't sent again with the same prompt.</summary>
public class AiReviewedListing : ITenantOwned
{
    public Guid AgencyId { get; set; }

    public Guid ListingId { get; set; }

    public required string ContentHash { get; set; }

    public required string PromptVersion { get; set; }

    public Guid RunId { get; set; }

    public DateTimeOffset ReviewedAt { get; set; }
}

public class AiReviewRunConfiguration : IEntityTypeConfiguration<AiReviewRun>
{
    public void Configure(EntityTypeBuilder<AiReviewRun> builder)
    {
        builder.ToTable("ai_review_runs");
        builder.HasKey(r => r.Id);
        builder.HasAlternateKey(r => new { r.AgencyId, r.Id });
        builder.HasIndex(r => new { r.AgencyId, r.RequestedAt });
        builder.Property(r => r.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(r => r.BatchId).HasMaxLength(120);
        builder.Property(r => r.Error).HasMaxLength(60);
    }
}

public class AiReviewedListingConfiguration : IEntityTypeConfiguration<AiReviewedListing>
{
    public void Configure(EntityTypeBuilder<AiReviewedListing> builder)
    {
        builder.ToTable("ai_reviewed_listings");
        builder.HasKey(r => new { r.AgencyId, r.ListingId });
        builder.Property(r => r.ContentHash).HasMaxLength(64);
        builder.Property(r => r.PromptVersion).HasMaxLength(40);
    }
}
