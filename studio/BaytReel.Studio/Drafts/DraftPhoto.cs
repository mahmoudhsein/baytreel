using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BaytReel.Studio.Drafts;

public enum PhotoStatus
{
    /// <summary>The upload URL was issued; the file hasn't been confirmed yet.</summary>
    Uploading,

    /// <summary>Uploaded and type-checked; waiting for the malware scan. Hidden from everyone until it passes.</summary>
    Scanning,

    Ready,

    /// <summary>Failed the safety check; the file was deleted.</summary>
    Rejected,
}

/// <summary>A photo sent with a note or email for a draft. It's attached to the draft when the draft is created.</summary>
public class DraftPhoto : ITenantOwned
{
    public Guid AgencyId { get; set; }

    public Guid Id { get; set; }

    public Guid? DraftId { get; set; }

    /// <summary>Position among the draft's photos (first is the cover).</summary>
    public int Position { get; set; }

    /// <summary>Object storage key, under <c>agencies/{agencyId}/studio/</c>.</summary>
    public required string StorageKey { get; set; }

    public required string ContentType { get; set; }

    public long SizeBytes { get; set; }

    public PhotoStatus Status { get; set; }

    public Guid CreatedByUserId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

public class DraftPhotoConfiguration : IEntityTypeConfiguration<DraftPhoto>
{
    public void Configure(EntityTypeBuilder<DraftPhoto> builder)
    {
        builder.ToTable("draft_photos");
        builder.HasKey(p => p.Id);
        builder.HasAlternateKey(p => new { p.AgencyId, p.Id });
        builder.HasIndex(p => new { p.AgencyId, p.DraftId, p.Position });
        builder.Property(p => p.StorageKey).HasMaxLength(300);
        builder.Property(p => p.ContentType).HasMaxLength(40);
        builder.Property(p => p.Status).HasConversion<string>().HasMaxLength(20);
    }
}
