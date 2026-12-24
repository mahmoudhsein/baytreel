using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BaytReel.Studio.Social.Share;

/// <summary>
/// The agency's Zernio profile (one per agency, made the first time it connects Facebook or Instagram): the group that holds its connected
/// pages. <see cref="ExternalKey"/> is the random key BaytReel gave Zernio as the profile's <c>externalId</c>; every webhook carries it back,
/// and it is also the agency's route (<c>core.channel_routes</c>, channel <see cref="SocialShare.Channel"/>).
/// </summary>
public class ZernioProfile : ITenantOwned
{
    public Guid AgencyId { get; set; }

    public required string ZernioProfileId { get; set; }

    public required string ExternalKey { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>A Facebook Page or Instagram account the agency connected for sharing posts.</summary>
public class SocialAccount : ITenantOwned
{
    public Guid AgencyId { get; set; }

    public Guid Id { get; set; }

    /// <summary><c>facebook</c> or <c>instagram</c>.</summary>
    public required string Platform { get; set; }

    public required string ZernioAccountId { get; set; }

    /// <summary>The Page name or Instagram handle, as Zernio reports it; shown to staff.</summary>
    public string? Name { get; set; }

    public string? Username { get; set; }

    /// <summary>Zernio reported the connection broken (a token expired or access was removed): the agency must connect it again.</summary>
    public bool NeedsReconnect { get; set; }

    public DateTimeOffset ConnectedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

public enum PublicationStatus
{
    /// <summary>Staff pressed Publish; the job has not handed it to Zernio yet.</summary>
    Queued,

    /// <summary>Zernio accepted it and is publishing.</summary>
    Publishing,

    Published,

    Failed,

    Cancelled,
}

/// <summary>
/// One post shared to one connected page by a person pressing Publish. The result comes from Zernio's webhook (or a refresh): accepted is
/// not published.
/// </summary>
public class SocialPublication : ITenantOwned
{
    public Guid AgencyId { get; set; }

    public Guid Id { get; set; }

    public Guid PostId { get; set; }

    /// <summary>The connected page at the time; kept (as <see cref="Platform"/>, <see cref="AccountName"/>) when the page is disconnected later.</summary>
    public Guid? AccountId { get; set; }

    public required string Platform { get; set; }

    public string? AccountName { get; set; }

    public required string ZernioAccountId { get; set; }

    public required string Caption { get; set; }

    /// <summary>Storage keys of the JPEG images, in order.</summary>
    public List<string> ImageKeys { get; set; } = [];

    public PublicationStatus Status { get; set; }

    public string? ZernioPostId { get; set; }

    /// <summary>The live post's address once it is published.</summary>
    public string? PublishedUrl { get; set; }

    /// <summary>Why it failed: a short machine-readable code the web app translates.</summary>
    public string? Error { get; set; }

    /// <summary>What Zernio or the platform said; shown to staff as text.</summary>
    public string? ErrorDetail { get; set; }

    public Guid RequestedByUserId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public DateTimeOffset? PublishedAt { get; set; }
}

/// <summary>A webhook delivery Zernio sent, stored so it is handled once (<c>EventId</c> is Zernio's own id) and by a job, not in the request.</summary>
public class SocialWebhookEvent : ITenantOwned
{
    public Guid AgencyId { get; set; }

    public Guid Id { get; set; }

    public required string EventId { get; set; }

    public required string Event { get; set; }

    public required string Payload { get; set; }

    public DateTimeOffset ReceivedAt { get; set; }

    public DateTimeOffset? ProcessedAt { get; set; }
}

public class ZernioProfileConfiguration : IEntityTypeConfiguration<ZernioProfile>
{
    public void Configure(EntityTypeBuilder<ZernioProfile> builder)
    {
        builder.ToTable("zernio_profiles");
        builder.HasKey(p => p.AgencyId);
        builder.Property(p => p.AgencyId).ValueGeneratedNever();
        builder.Property(p => p.ZernioProfileId).IsRequired().HasMaxLength(64);
        builder.Property(p => p.ExternalKey).IsRequired().HasMaxLength(64);
    }
}

public class SocialAccountConfiguration : IEntityTypeConfiguration<SocialAccount>
{
    public void Configure(EntityTypeBuilder<SocialAccount> builder)
    {
        builder.ToTable("zernio_social_accounts");
        builder.HasKey(a => a.Id);
        builder.HasAlternateKey(a => new { a.AgencyId, a.Id });
        builder.HasIndex(a => new { a.AgencyId, a.ZernioAccountId }).IsUnique();
        builder.Property(a => a.Platform).IsRequired().HasMaxLength(20);
        builder.Property(a => a.ZernioAccountId).IsRequired().HasMaxLength(64);
        builder.Property(a => a.Name).HasMaxLength(200);
        builder.Property(a => a.Username).HasMaxLength(200);
    }
}

public class SocialPublicationConfiguration : IEntityTypeConfiguration<SocialPublication>
{
    public void Configure(EntityTypeBuilder<SocialPublication> builder)
    {
        builder.ToTable("social_publications");
        builder.HasKey(p => p.Id);
        builder.HasAlternateKey(p => new { p.AgencyId, p.Id });
        builder.HasIndex(p => new { p.AgencyId, p.PostId, p.CreatedAt });
        builder.HasIndex(p => new { p.AgencyId, p.ZernioPostId });
        builder.Property(p => p.Platform).IsRequired().HasMaxLength(20);
        builder.Property(p => p.AccountName).HasMaxLength(200);
        builder.Property(p => p.ZernioAccountId).IsRequired().HasMaxLength(64);
        builder.Property(p => p.Caption).IsRequired().HasMaxLength(SocialPostConfiguration.CaptionMaxLength);
        builder.Property(p => p.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(p => p.ZernioPostId).HasMaxLength(64);
        builder.Property(p => p.PublishedUrl).HasMaxLength(500);
        builder.Property(p => p.Error).HasMaxLength(60);
        builder.Property(p => p.ErrorDetail).HasMaxLength(500);
    }
}

public class SocialWebhookEventConfiguration : IEntityTypeConfiguration<SocialWebhookEvent>
{
    public void Configure(EntityTypeBuilder<SocialWebhookEvent> builder)
    {
        builder.ToTable("social_webhook_events");
        builder.HasKey(e => e.Id);
        builder.HasIndex(e => new { e.AgencyId, e.EventId }).IsUnique();
        builder.Property(e => e.EventId).IsRequired().HasMaxLength(100);
        builder.Property(e => e.Event).IsRequired().HasMaxLength(60);
        builder.Property(e => e.Payload).IsRequired();
    }
}

/// <summary>Names the sharing feature uses.</summary>
public static class SocialShare
{
    /// <summary>The channel of the agency's route (<c>core.channel_routes</c>): the key is the profile's <c>externalId</c>.</summary>
    public const string Channel = "zernio-social";

    public const string Facebook = "facebook";

    public const string Instagram = "instagram";

    public static bool IsPlatform(string? platform) => platform is Facebook or Instagram;

    /// <summary>Facebook refuses an image over 4 MB; the browser draws JPEGs of about 1080 px, far below that.</summary>
    public const int MaxImageBytes = 4 * 1024 * 1024;

    public const int MaxImages = 10;
}
