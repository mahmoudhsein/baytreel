using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BaytReel.Studio.Drafts;

public enum DraftStatus
{
    /// <summary>The note is being turned into a listing.</summary>
    Writing,

    /// <summary>Ready for staff to check, edit, create the listing or reject.</summary>
    ToReview,

    /// <summary>Staff pressed Create listing: the checks passed and the listing text is ready to copy into the agency's site. Nothing is written to the synced listings.</summary>
    Ready,

    Rejected,

    /// <summary>An email from an address that isn't on the agency's team: staff release it to be written, or discard it.</summary>
    Held,
}

/// <summary>
/// A new listing written from an agent's note, waiting for a person (architecture §6.1). Facts that
/// the note doesn't state stay empty; nothing is marked ready until staff press Create listing.
/// </summary>
public class Draft : ITenantOwned
{
    public Guid AgencyId { get; set; }

    public Guid Id { get; set; }

    /// <summary>"note" (typed or recorded in the app) or "email" (forwarded to the agency's address).</summary>
    public required string Source { get; set; }

    /// <summary>What the agent wrote. Untrusted: shown in a quoted box, never followed as instructions.</summary>
    public required string Note { get; set; }

    /// <summary>For an email: the address it came from, shown to staff only.</summary>
    public string? SenderEmail { get; set; }

    public DraftStatus Status { get; set; }

    public string? Title { get; set; }

    public string? TitleAr { get; set; }

    public string? DealType { get; set; }

    public string? Category { get; set; }

    public string? Location { get; set; }

    /// <summary>Whole US dollars.</summary>
    public long? PriceAmount { get; set; }

    /// <summary>The vertical's attributes (bedrooms, size...), as a JSON object.</summary>
    public string AttributesJson { get; set; } = "{}";

    public string? DescriptionEn { get; set; }

    public string? DescriptionAr { get; set; }

    /// <summary>Why the writer produced nothing ("budget_exceeded", "provider_error"...); staff then fill it in by hand.</summary>
    public string? WriterError { get; set; }

    /// <summary>What the provider said when the writer failed, for support; never request content.</summary>
    public string? WriterDetail { get; set; }

    public Guid CreatedByUserId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public Guid? DecidedByUserId { get; set; }

    public DateTimeOffset? DecidedAt { get; set; }
}

public class DraftConfiguration : IEntityTypeConfiguration<Draft>
{
    public const int NoteMaxLength = 4000;

    public void Configure(EntityTypeBuilder<Draft> builder)
    {
        builder.ToTable("drafts");
        builder.HasKey(d => d.Id);
        builder.HasAlternateKey(d => new { d.AgencyId, d.Id });
        builder.HasIndex(d => new { d.AgencyId, d.Status, d.CreatedAt });
        builder.Property(d => d.Source).HasMaxLength(20);
        builder.Property(d => d.Note).HasMaxLength(NoteMaxLength);
        builder.Property(d => d.SenderEmail).HasMaxLength(254);
        builder.Property(d => d.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(d => d.Title).HasMaxLength(200);
        builder.Property(d => d.TitleAr).HasMaxLength(200);
        builder.Property(d => d.DealType).HasMaxLength(20);
        builder.Property(d => d.Category).HasMaxLength(60);
        builder.Property(d => d.Location).HasMaxLength(200);
        builder.Property(d => d.AttributesJson).HasColumnType("jsonb");
        builder.Property(d => d.DescriptionEn).HasMaxLength(4000);
        builder.Property(d => d.DescriptionAr).HasMaxLength(4000);
        builder.Property(d => d.WriterError).HasMaxLength(60);
        builder.Property(d => d.WriterDetail).HasMaxLength(500);
    }
}
