using System.Text.Json;
using BaytReel.Core.Common;
using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BaytReel.Core.Listings;

/// <summary>
/// One catalog item: the agency's single view of it, whichever sources it came from (architecture
/// §4.4). Vertical-specific fields are in <see cref="Attributes"/>, checked by the vertical definition.
/// Every change writes a <see cref="ListingVersion"/>.
/// </summary>
public class Listing : ITenantOwned
{
    public Guid AgencyId { get; set; }

    public Guid Id { get; set; }

    public required string Vertical { get; set; }

    /// <summary>The agency's reference, normalized (uppercase, no leading '#'). Not unique: duplicates are a finding.</summary>
    public string? Ref { get; set; }

    public ListingStatus Status { get; set; } = ListingStatus.Active;

    /// <summary>"sale" or "rent" for real estate; the vertical lists the allowed values.</summary>
    public string? DealType { get; set; }

    public string? Category { get; set; }

    public string? Title { get; set; }

    public string? Description { get; set; }

    /// <summary>Whole units of <see cref="PriceCurrency"/>.</summary>
    public long? PriceAmount { get; set; }

    public string? PriceCurrency { get; set; }

    public PricePeriod? PricePeriod { get; set; }

    /// <summary>Location as the source writes it ("Achrafieh, Beirut"); matched to an area later.</summary>
    public string? Location { get; set; }

    public Dictionary<string, JsonElement> Attributes { get; set; } = [];

    /// <summary>Hash of <see cref="ListingContent"/>; a new version is written only when it changes.</summary>
    public required string ContentHash { get; set; }

    public DateTimeOffset FirstSeenAt { get; set; }

    public DateTimeOffset LastSeenAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public List<ListingPhoto> Photos { get; set; } = [];
}

public enum ListingStatus
{
    Draft,
    Active,

    /// <summary>Missing from two consecutive complete syncs.</summary>
    PossiblyRemoved,

    /// <summary>Missing from a third complete sync, or confirmed by staff. Never set by a check.</summary>
    Removed,
}

public enum PricePeriod
{
    Total,
    Monthly,
    Yearly,
}

/// <summary>A photo, in order. Fingerprints and quality scores come with photo processing (Phase 1).</summary>
public class ListingPhoto : ITenantOwned
{
    public Guid AgencyId { get; set; }

    public Guid Id { get; set; }

    public Guid ListingId { get; set; }

    public int Position { get; set; }

    /// <summary>Where the source shows it.</summary>
    public required string SourceUrl { get; set; }

    /// <summary>Our copy in object storage, once downloaded.</summary>
    public string? StorageKey { get; set; }

    /// <summary>The photo's text on the source (an image's alt text), when the source has one.</summary>
    public string? Caption { get; set; }
}

internal static class JsonColumn
{
    /// <summary>Stores the value as jsonb through <see cref="JsonDefaults"/>, compared by its JSON.</summary>
    public static PropertyBuilder<T> AsJsonb<T>(this PropertyBuilder<T> property) where T : class, new() =>
        property
            .HasColumnType("jsonb")
            .HasConversion(
                v => JsonSerializer.Serialize(v, JsonDefaults.Options),
                v => JsonSerializer.Deserialize<T>(v, JsonDefaults.Options) ?? new T(),
                new ValueComparer<T>(
                    (a, b) => JsonSerializer.Serialize(a, JsonDefaults.Options) == JsonSerializer.Serialize(b, JsonDefaults.Options),
                    v => JsonSerializer.Serialize(v, JsonDefaults.Options).GetHashCode(),
                    v => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(v, JsonDefaults.Options), JsonDefaults.Options)!));
}

public class ListingConfiguration : IEntityTypeConfiguration<Listing>
{
    public void Configure(EntityTypeBuilder<Listing> builder)
    {
        builder.HasKey(l => l.Id);
        builder.HasAlternateKey(l => new { l.AgencyId, l.Id });
        builder.HasIndex(l => new { l.AgencyId, l.Ref });
        builder.HasIndex(l => new { l.AgencyId, l.Status });
        builder.Property(l => l.Vertical).HasMaxLength(40);
        builder.Property(l => l.Ref).HasMaxLength(40);
        builder.Property(l => l.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(l => l.DealType).HasMaxLength(20);
        builder.Property(l => l.Category).HasMaxLength(80);
        builder.Property(l => l.Title).HasMaxLength(500);
        builder.Property(l => l.Description).HasMaxLength(20_000);
        builder.Property(l => l.PriceCurrency).HasMaxLength(3);
        builder.Property(l => l.PricePeriod).HasConversion<string>().HasMaxLength(20);
        builder.Property(l => l.Location).HasMaxLength(200);
        builder.Property(l => l.Attributes).AsJsonb();
        builder.Property(l => l.ContentHash).HasMaxLength(64);
        builder.HasMany(l => l.Photos).WithOne().HasForeignKey(p => new { p.AgencyId, p.ListingId })
            .HasPrincipalKey(l => new { l.AgencyId, l.Id }).OnDelete(DeleteBehavior.Cascade);
    }
}

public class ListingPhotoConfiguration : IEntityTypeConfiguration<ListingPhoto>
{
    public void Configure(EntityTypeBuilder<ListingPhoto> builder)
    {
        builder.ToTable("listing_photos");
        builder.HasKey(p => p.Id);
        builder.HasIndex(p => new { p.AgencyId, p.ListingId, p.Position });
        builder.Property(p => p.SourceUrl).HasMaxLength(2000);
        builder.Property(p => p.StorageKey).HasMaxLength(500);
        builder.Property(p => p.Caption).HasMaxLength(ListingStore.CaptionMaxLength);
    }
}
