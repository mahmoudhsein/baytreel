using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BaytReel.Assistant.Leads;

public enum LeadStatus
{
    /// <summary>Just logged; nobody has followed up yet.</summary>
    New,

    /// <summary>The team owes the lead a follow-up.</summary>
    Waiting,

    Closed,
}

/// <summary>Where the lead came from, as staff record it.</summary>
public enum LeadChannel
{
    Whatsapp,

    Call,

    Other,
}

/// <summary>Who wrote a message in a lead's conversation.</summary>
public enum MessageSide
{
    Lead,

    Team,
}

/// <summary>
/// Someone looking for a property who got in touch (docs/assistant-plan.md, step 1). Staff log what the lead said
/// and what the team answered; nothing is sent from here.
/// </summary>
public class Lead : ITenantOwned
{
    public Guid AgencyId { get; set; }

    public Guid Id { get; set; }

    /// <summary>What staff call the lead; a number ("Lead 12") is shown when empty.</summary>
    public string? Name { get; set; }

    /// <summary>E.164; shown to staff only, never sent to the AI.</summary>
    public string? Phone { get; set; }

    public LeadChannel Channel { get; set; }

    public LeadStatus Status { get; set; }

    public string? Note { get; set; }

    /// <summary>Per-agency running number, for "Lead 12".</summary>
    public int Number { get; set; }

    public Guid CreatedByUserId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>When the last message was logged, or the lead was created.</summary>
    public DateTimeOffset LastActivityAt { get; set; }

    public DateTimeOffset? ClosedAt { get; set; }
}

/// <summary>One thing the lead said, or one thing the team answered. Untrusted text: shown as text only.</summary>
public class LeadMessage : ITenantOwned
{
    public Guid AgencyId { get; set; }

    public Guid Id { get; set; }

    public Guid LeadId { get; set; }

    public MessageSide Side { get; set; }

    public required string Text { get; set; }

    public Guid CreatedByUserId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

public class LeadConfiguration : IEntityTypeConfiguration<Lead>
{
    public const int NameMaxLength = 120;

    public const int NoteMaxLength = 2000;

    public void Configure(EntityTypeBuilder<Lead> builder)
    {
        builder.ToTable("leads");
        builder.HasKey(l => l.Id);
        builder.HasAlternateKey(l => new { l.AgencyId, l.Id });
        builder.HasIndex(l => new { l.AgencyId, l.Number }).IsUnique();
        builder.HasIndex(l => new { l.AgencyId, l.Status, l.LastActivityAt });
        builder.Property(l => l.Name).HasMaxLength(NameMaxLength);
        builder.Property(l => l.Phone).HasMaxLength(20);
        builder.Property(l => l.Channel).HasConversion<string>().HasMaxLength(20);
        builder.Property(l => l.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(l => l.Note).HasMaxLength(NoteMaxLength);
    }
}

public class LeadMessageConfiguration : IEntityTypeConfiguration<LeadMessage>
{
    public const int TextMaxLength = 4000;

    public void Configure(EntityTypeBuilder<LeadMessage> builder)
    {
        builder.ToTable("lead_messages");
        builder.HasKey(m => m.Id);
        builder.HasIndex(m => new { m.AgencyId, m.LeadId, m.CreatedAt });
        builder.HasOne<Lead>().WithMany().HasForeignKey(m => new { m.AgencyId, m.LeadId })
            .HasPrincipalKey(l => new { l.AgencyId, l.Id }).OnDelete(DeleteBehavior.Cascade);
        builder.Property(m => m.Side).HasConversion<string>().HasMaxLength(20);
        builder.Property(m => m.Text).HasMaxLength(TextMaxLength);
    }
}
