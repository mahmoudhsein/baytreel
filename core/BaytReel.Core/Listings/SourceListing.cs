using System.Text.Json;
using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BaytReel.Core.Listings;

/// <summary>Where an agency's listings come from (architecture §4.5). Health and runs come with the sync.</summary>
public class ListingSource : ITenantOwned
{
    public Guid AgencyId { get; set; }

    public Guid Id { get; set; }

    public ListingSourceKind Kind { get; set; }

    public required string Name { get; set; }

    public string Vertical { get; set; } = Verticals.RealEstate.RealEstateVertical.VerticalId;

    /// <summary>Kind-specific settings (for a website: allowed hosts, index URL, selectors, REF pattern).</summary>
    public Dictionary<string, JsonElement> Config { get; set; } = [];

    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Where the agency's written permission to read its website is filed (document, date). A website
    /// source without it never syncs (architecture §4.5).
    /// </summary>
    public string? PermissionNote { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>A file source's current import file in object storage; replaced (and the old one deleted) on each upload.</summary>
    public string? CurrentFileKey { get; set; }

    public DateTimeOffset? CurrentFileUploadedAt { get; set; }

    /// <summary>The current file's name on the uploader's computer, shown so the admin knows what Sync now will read.</summary>
    public string? CurrentFileName { get; set; }

    /// <summary>Testing only: syncs read just the first this-many listings and count as incomplete. Null reads all.</summary>
    public int? TestLimit { get; set; }

    public const int MaxTestLimit = 20_000;
}

public enum ListingSourceKind
{
    Website,
    File,
    Api,
    Manual,
}

/// <summary>One listing as one source knows it. The same unit on the website and in a CSV is two rows pointing at one listing.</summary>
public class SourceListing : ITenantOwned
{
    public Guid AgencyId { get; set; }

    public Guid Id { get; set; }

    public Guid SourceId { get; set; }

    /// <summary>The source's own key: page id, CRM id, file row REF.</summary>
    public required string ExternalId { get; set; }

    public Guid ListingId { get; set; }

    public string? SourceUrl { get; set; }

    /// <summary>Hash of what the source returned, before mapping.</summary>
    public string? RawHash { get; set; }

    public DateTimeOffset FirstSeenAt { get; set; }

    public DateTimeOffset LastSeenAt { get; set; }

    /// <summary>Set when a complete run didn't find it; cleared when it reappears.</summary>
    public DateTimeOffset? MissingSince { get; set; }

    /// <summary>Consecutive complete runs that didn't find it (2 → possibly removed, 3 → removed).</summary>
    public int MissedCompleteRuns { get; set; }
}

/// <summary>Who made a listing change.</summary>
public enum ListingActor
{
    Sync,
    Import,
    Staff,
    AiDraftApproved,
}

/// <summary>Every change to a listing: snapshots before and after, and the changed fields.</summary>
public class ListingVersion : ITenantOwned
{
    public Guid AgencyId { get; set; }

    public Guid Id { get; set; }

    public Guid ListingId { get; set; }

    public DateTimeOffset ChangedAt { get; set; }

    public ListingActor ActorType { get; set; }

    public Guid? ActorUserId { get; set; }

    public Guid? SourceId { get; set; }

    /// <summary>Null for the first version.</summary>
    public JsonDocument? Before { get; set; }

    public required JsonDocument After { get; set; }

    /// <summary>Names of the changed fields ("price_amount", "attributes.bedrooms", "status").</summary>
    public List<string> ChangedFields { get; set; } = [];
}

public class ListingSourceConfiguration : IEntityTypeConfiguration<ListingSource>
{
    public void Configure(EntityTypeBuilder<ListingSource> builder)
    {
        builder.HasKey(s => s.Id);
        builder.HasAlternateKey(s => new { s.AgencyId, s.Id });
        builder.Property(s => s.Kind).HasConversion<string>().HasMaxLength(20);
        builder.Property(s => s.Name).HasMaxLength(120);
        builder.Property(s => s.Vertical).HasMaxLength(40);
        builder.Property(s => s.Config).AsJsonb();
        builder.Property(s => s.PermissionNote).HasMaxLength(500);
        builder.Property(s => s.CurrentFileKey).HasMaxLength(300);
        builder.Property(s => s.CurrentFileName).HasMaxLength(200);
        builder.HasIndex(s => new { s.AgencyId, s.Name }).IsUnique();
    }
}

public class SourceListingConfiguration : IEntityTypeConfiguration<SourceListing>
{
    public void Configure(EntityTypeBuilder<SourceListing> builder)
    {
        builder.HasKey(s => s.Id);
        builder.HasIndex(s => new { s.AgencyId, s.SourceId, s.ExternalId }).IsUnique();
        builder.HasIndex(s => new { s.AgencyId, s.ListingId });
        builder.Property(s => s.ExternalId).HasMaxLength(500);
        builder.Property(s => s.SourceUrl).HasMaxLength(2000);
        builder.Property(s => s.RawHash).HasMaxLength(64);
        builder.HasOne<ListingSource>().WithMany().HasForeignKey(s => new { s.AgencyId, s.SourceId })
            .HasPrincipalKey(s => new { s.AgencyId, s.Id }).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Listing>().WithMany().HasForeignKey(s => new { s.AgencyId, s.ListingId })
            .HasPrincipalKey(l => new { l.AgencyId, l.Id }).OnDelete(DeleteBehavior.Cascade);
    }
}

public class ListingVersionConfiguration : IEntityTypeConfiguration<ListingVersion>
{
    public void Configure(EntityTypeBuilder<ListingVersion> builder)
    {
        builder.HasKey(v => v.Id);
        builder.HasIndex(v => new { v.AgencyId, v.ListingId, v.ChangedAt });
        builder.Property(v => v.ActorType).HasConversion<string>().HasMaxLength(30);
        builder.HasOne<Listing>().WithMany().HasForeignKey(v => new { v.AgencyId, v.ListingId })
            .HasPrincipalKey(l => new { l.AgencyId, l.Id }).OnDelete(DeleteBehavior.Cascade);
    }
}
