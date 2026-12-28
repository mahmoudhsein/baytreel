using System.Text.Json;
using BaytReel.Core.Listings;
using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BaytReel.Core.Checks;

/// <summary>
/// Something a check found on a listing (architecture §4.8). Findings only propose: nothing changes a
/// listing until a person approves it, and nothing is ever marked sold or removed by a check.
/// </summary>
public class Finding : ITenantOwned
{
    public Guid AgencyId { get; set; }

    public Guid Id { get; set; }

    public Guid ListingId { get; set; }

    /// <summary>"duplicate_ref", "deal_type_price", ...</summary>
    public required string CheckCode { get; set; }

    /// <summary>A rule change bumps it: new findings on the next run, old ones never rewritten.</summary>
    public int CheckVersion { get; set; }

    public FindingKind Kind { get; set; }

    public FindingSeverity Severity { get; set; }

    public FindingSource Source { get; set; } = FindingSource.Rule;

    /// <summary>The listing field it is about ("price_amount", "title", "attributes.bedrooms"), if any.</summary>
    public string? Field { get; set; }

    public string? CurrentValue { get; set; }

    /// <summary>Never set for <see cref="FindingKind.Verify"/>.</summary>
    public string? SuggestedValue { get; set; }

    /// <summary>Values for the translated explanation (the web app's <c>checks.{code}</c> text).</summary>
    public Dictionary<string, string> Params { get; set; } = [];

    /// <summary>What the check saw: related listing ids, medians, matched words.</summary>
    public Dictionary<string, JsonElement> Evidence { get; set; } = [];

    public decimal? Confidence { get; set; }

    public FindingStatus Status { get; set; } = FindingStatus.Open;

    /// <summary>Identifies "the same finding" across runs: code, version, field and suggestion.</summary>
    public required string Fingerprint { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? ClosedAt { get; set; }
}

public enum FindingKind
{
    /// <summary>A rule proves it; may have a suggested value. Only explicitly safe rule suggestions can be bulk-approved.</summary>
    Confirmed,

    /// <summary>The AI or statistics suspect it; reviewed one by one except sampled, explicitly safe rule suggestions.</summary>
    Likely,

    /// <summary>A person must check; no suggested value.</summary>
    Verify,
}

public enum FindingSeverity
{
    Serious,
    Missing,
    Polish,
}

public enum FindingSource
{
    Rule,
    Ai,
}

public enum FindingStatus
{
    Open,

    /// <summary>A later run no longer found it (the listing changed).</summary>
    Resolved,

    /// <summary>A reviewer approved it (Fix, Phase 1).</summary>
    Accepted,

    /// <summary>A reviewer rejected it; the same finding isn't raised again.</summary>
    Rejected,
}

public class FindingConfiguration : IEntityTypeConfiguration<Finding>
{
    public void Configure(EntityTypeBuilder<Finding> builder)
    {
        builder.HasKey(f => f.Id);
        builder.HasIndex(f => new { f.AgencyId, f.ListingId, f.Status });
        builder.HasIndex(f => new { f.AgencyId, f.Status, f.CheckCode });
        builder.Property(f => f.CheckCode).HasMaxLength(60);
        builder.Property(f => f.Kind).HasConversion<string>().HasMaxLength(20);
        builder.Property(f => f.Severity).HasConversion<string>().HasMaxLength(20);
        builder.Property(f => f.Source).HasConversion<string>().HasMaxLength(20);
        builder.Property(f => f.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(f => f.Field).HasMaxLength(80);
        builder.Property(f => f.CurrentValue).HasMaxLength(1000);
        builder.Property(f => f.SuggestedValue).HasMaxLength(1000);
        builder.Property(f => f.Params).AsJsonb();
        builder.Property(f => f.Evidence).AsJsonb();
        builder.Property(f => f.Confidence).HasPrecision(4, 3);
        builder.Property(f => f.Fingerprint).HasMaxLength(64);
        builder.HasOne<Listing>().WithMany().HasForeignKey(f => new { f.AgencyId, f.ListingId })
            .HasPrincipalKey(l => new { l.AgencyId, l.Id }).OnDelete(DeleteBehavior.Cascade);
    }
}
