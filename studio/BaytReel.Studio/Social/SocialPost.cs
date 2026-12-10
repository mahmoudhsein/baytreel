using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BaytReel.Studio.Social;

public enum PostStatus
{
    /// <summary>The captions are being written.</summary>
    Writing,

    /// <summary>Ready for staff to edit, copy and use.</summary>
    Ready,
}

/// <summary>
/// A social post for an approved draft (architecture §6.2): a caption in English and in Arabic, written from the
/// listing's facts only, and the photo to use as the cover. Nothing is published; staff copy and post it themselves.
/// </summary>
public class SocialPost : ITenantOwned
{
    public Guid AgencyId { get; set; }

    public Guid Id { get; set; }

    public Guid DraftId { get; set; }

    public string? CaptionEn { get; set; }

    public string? CaptionAr { get; set; }

    /// <summary>One of the draft's photos; the first when null.</summary>
    public Guid? CoverPhotoId { get; set; }

    public PostStatus Status { get; set; }

    /// <summary>Why the writer produced nothing; staff then write the captions by hand.</summary>
    public string? WriterError { get; set; }

    public string? WriterDetail { get; set; }

    public Guid CreatedByUserId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

public class SocialPostConfiguration : IEntityTypeConfiguration<SocialPost>
{
    public const int CaptionMaxLength = 2200;

    public void Configure(EntityTypeBuilder<SocialPost> builder)
    {
        builder.ToTable("social_posts");
        builder.HasKey(p => p.Id);
        builder.HasAlternateKey(p => new { p.AgencyId, p.Id });
        builder.HasIndex(p => new { p.AgencyId, p.DraftId, p.CreatedAt });
        builder.Property(p => p.CaptionEn).HasMaxLength(CaptionMaxLength);
        builder.Property(p => p.CaptionAr).HasMaxLength(CaptionMaxLength);
        builder.Property(p => p.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(p => p.WriterError).HasMaxLength(60);
        builder.Property(p => p.WriterDetail).HasMaxLength(500);
    }
}
