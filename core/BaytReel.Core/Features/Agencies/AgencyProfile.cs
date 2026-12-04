using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BaytReel.Core.Features.Agencies;

/// <summary>
/// Structured settings products read so generated content sounds like the agency (architecture
/// §4.3a). Phase 0 has brand, contacts and the REF pattern; Studio adds voice and templates.
/// </summary>
public class AgencyProfile : ITenantOwned
{
    public Guid AgencyId { get; set; }

    public string? DisplayNameEn { get; set; }

    public string? DisplayNameAr { get; set; }

    /// <summary>Storage key of the logo (agencies/{id}/...), never a URL.</summary>
    public string? LogoKey { get; set; }

    /// <summary>Brand colour as #rrggbb.</summary>
    public string? PrimaryColor { get; set; }

    public string? Website { get; set; }

    /// <summary>Office phones in E.164.</summary>
    public List<string> OfficePhones { get; set; } = [];

    /// <summary>The agency's WhatsApp number in E.164, for wa.me links.</summary>
    public string? WhatsAppNumber { get; set; }

    public string? AddressLine { get; set; }

    /// <summary>
    /// Regular expression a REF must match, with an optional named group <c>agent</c> that identifies
    /// the listing's agent (e.g. <c>^(?&lt;agent&gt;[A-Z]{2})\d{4,6}$</c>). Empty when REFs carry no meaning.
    /// </summary>
    public string? RefPattern { get; set; }

    /// <summary>
    /// A listing listed longer ago than this many months, and still active, gets a "possibly outdated" finding
    /// asking a person to confirm it's still available. 0 turns the check off.
    /// </summary>
    public int OutdatedAfterMonths { get; set; } = DefaultOutdatedAfterMonths;

    public const int DefaultOutdatedAfterMonths = 6;

    public const int MaxOutdatedAfterMonths = 60;

    public DateTimeOffset UpdatedAt { get; set; }
}

public class AgencyProfileConfiguration : IEntityTypeConfiguration<AgencyProfile>
{
    public void Configure(EntityTypeBuilder<AgencyProfile> builder)
    {
        builder.HasKey(p => p.AgencyId);
        builder.HasOne<Agency>().WithOne().HasForeignKey<AgencyProfile>(p => p.AgencyId).OnDelete(DeleteBehavior.Cascade);
        builder.Property(p => p.DisplayNameEn).HasMaxLength(120);
        builder.Property(p => p.DisplayNameAr).HasMaxLength(120);
        builder.Property(p => p.LogoKey).HasMaxLength(300);
        builder.Property(p => p.PrimaryColor).HasMaxLength(7);
        builder.Property(p => p.Website).HasMaxLength(200);
        builder.Property(p => p.WhatsAppNumber).HasMaxLength(16);
        builder.Property(p => p.AddressLine).HasMaxLength(200);
        builder.Property(p => p.RefPattern).HasMaxLength(200);
    }
}
