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
/// A social post for an approved draft or a synced listing (architecture §6.2): a caption in English and in Arabic, written from the
/// listing's facts only, and the photo to use as the cover. Nothing is published; staff copy and post it themselves.
/// </summary>
public class SocialPost : ITenantOwned
{
    public Guid AgencyId { get; set; }

    public Guid Id { get; set; }

    /// <summary>The approved draft the post is for; null when it is for one of the agency's synced listings.</summary>
    public Guid? DraftId { get; set; }

    /// <summary>The synced listing (<c>core.listings</c>) the post is for; null when it is for a draft. Exactly one of the two is set.</summary>
    public Guid? ListingId { get; set; }

    /// <summary>The formats staff asked for, comma-separated wire names (see <see cref="PostFormats"/>).</summary>
    public string Formats { get; set; } = PostFormats.InstagramPost;

    /// <summary>The Instagram post caption (with hashtags).</summary>
    public string? CaptionEn { get; set; }

    public string? CaptionAr { get; set; }

    /// <summary>The few words printed on the Instagram story image.</summary>
    public string? StoryEn { get; set; }

    public string? StoryAr { get; set; }

    /// <summary>The Facebook post caption.</summary>
    public string? FacebookEn { get; set; }

    public string? FacebookAr { get; set; }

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

    public const int StoryMaxLength = 300;

    public void Configure(EntityTypeBuilder<SocialPost> builder)
    {
        builder.ToTable("social_posts", t => t.HasCheckConstraint("ck_social_posts_one_source", "(draft_id IS NULL) <> (listing_id IS NULL)"));
        builder.HasKey(p => p.Id);
        builder.HasAlternateKey(p => new { p.AgencyId, p.Id });
        builder.HasIndex(p => new { p.AgencyId, p.DraftId, p.CreatedAt });
        builder.HasIndex(p => new { p.AgencyId, p.ListingId, p.CreatedAt });
        builder.Property(p => p.CaptionEn).HasMaxLength(CaptionMaxLength);
        builder.Property(p => p.CaptionAr).HasMaxLength(CaptionMaxLength);
        builder.Property(p => p.Formats).HasMaxLength(80).IsRequired();
        builder.Property(p => p.StoryEn).HasMaxLength(StoryMaxLength);
        builder.Property(p => p.StoryAr).HasMaxLength(StoryMaxLength);
        builder.Property(p => p.FacebookEn).HasMaxLength(CaptionMaxLength);
        builder.Property(p => p.FacebookAr).HasMaxLength(CaptionMaxLength);
        builder.Property(p => p.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(p => p.WriterError).HasMaxLength(60);
        builder.Property(p => p.WriterDetail).HasMaxLength(500);
    }
}

/// <summary>The formats a post can be made in, by wire name.</summary>
public static class PostFormats
{
    public const string InstagramPost = "instagram_post";

    public const string InstagramStory = "instagram_story";

    public const string FacebookPost = "facebook_post";

    public static readonly IReadOnlyList<string> All = [InstagramPost, InstagramStory, FacebookPost];

    /// <summary>The valid, de-duplicated formats in display order; null when any name is unknown or none is given.</summary>
    public static IReadOnlyList<string>? Normalize(IEnumerable<string>? requested)
    {
        var list = requested?.Select(f => f.Trim()).Where(f => f.Length > 0).Distinct().ToList();
        if (list is null || list.Count == 0 || list.Any(f => !All.Contains(f)))
        {
            return null;
        }

        return All.Where(list.Contains).ToList();
    }

    public static IReadOnlyList<string> Split(string formats) => formats.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
