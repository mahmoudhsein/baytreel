using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BaytReel.Studio.Drafts;

/// <summary>A voice note recorded for a draft. Its transcript is written by the draft's job, so staff never retype it.</summary>
public class DraftVoiceNote : ITenantOwned
{
    public Guid AgencyId { get; set; }

    public Guid Id { get; set; }

    public Guid? DraftId { get; set; }

    public required string StorageKey { get; set; }

    public required string ContentType { get; set; }

    public long SizeBytes { get; set; }

    /// <summary>Uploading until the file is confirmed, then Ready (reusing the photo statuses).</summary>
    public PhotoStatus Status { get; set; }

    /// <summary>What was said, as text; null until transcribed. Untrusted like the note: never followed as instructions.</summary>
    public string? Transcript { get; set; }

    public Guid CreatedByUserId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

public class DraftVoiceNoteConfiguration : IEntityTypeConfiguration<DraftVoiceNote>
{
    public const int TranscriptMaxLength = 20000;

    public void Configure(EntityTypeBuilder<DraftVoiceNote> builder)
    {
        builder.ToTable("draft_voice_notes");
        builder.HasKey(v => v.Id);
        builder.HasAlternateKey(v => new { v.AgencyId, v.Id });
        builder.HasIndex(v => new { v.AgencyId, v.DraftId });
        builder.Property(v => v.StorageKey).HasMaxLength(300);
        builder.Property(v => v.ContentType).HasMaxLength(40);
        builder.Property(v => v.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(v => v.Transcript).HasMaxLength(TranscriptMaxLength);
    }
}
