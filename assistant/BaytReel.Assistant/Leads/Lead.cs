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

/// <summary>Where the search for properties that fit what the lead asked for stands.</summary>
public enum LeadSearchState
{
    /// <summary>Nothing to search yet (no message from the lead).</summary>
    None,

    /// <summary>The request is being read and the listings searched.</summary>
    Searching,

    Done,

    /// <summary>The request couldn't be read; <see cref="Lead.SearchError"/> says why. Staff can try again.</summary>
    Failed,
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

    /// <summary>The team member who logged it; null for a lead who wrote in on WhatsApp.</summary>
    public Guid? CreatedByUserId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>When the last message was logged, or the lead was created.</summary>
    public DateTimeOffset LastActivityAt { get; set; }

    public DateTimeOffset? ClosedAt { get; set; }

    /// <summary>The team member who follows this lead up (a member of the agency; the one who logged it to begin with).</summary>
    public Guid? OwnerUserId { get; set; }

    /// <summary>The code of the consultant (from the agency profile's Agents tab) who follows this lead up, as staff pick.</summary>
    public string? OwnerAgentCode { get; set; }

    /// <summary>The day the lead is to be followed up, as staff set it.</summary>
    public DateOnly? FollowUpOn { get; set; }

    /// <summary>A person has taken over: BaytReel stays silent on this lead's WhatsApp chat.</summary>
    public bool HandedOff { get; set; }

    /// <summary>Why the Assistant handed over: visit, person, negotiation, other, unsupported_message, search_failed, no_reply or staff.</summary>
    public string? HandOffReason { get; set; }

    /// <summary>
    /// For a lead that began when the same number wrote again after its earlier lead was closed: that earlier lead. Staff can
    /// open it; its history is never shown to the lead or used for this lead's search.
    /// </summary>
    public Guid? PreviousLeadId { get; set; }

    /// <summary>The closing line ("the team can keep looking and arrange a visit or call") was sent: it goes out once per lead, never again.</summary>
    public bool ClosingSent { get; set; }

    /// <summary>When the agent was last alerted on WhatsApp about this lead (or when it was tried).</summary>
    public DateTimeOffset? AgentAlertAt { get; set; }

    /// <summary>How the agent alert went: sent, no_agent, agent_opted_out, not_connected, failed. Null before any attempt.</summary>
    public string? AgentAlertStatus { get; set; }

    /// <summary>Who was alerted (the agent's name, or their code, or "office").</summary>
    public string? AgentAlertName { get; set; }

    /// <summary>The lead asked to stop: nothing automated is sent to them any more.</summary>
    public bool OptedOut { get; set; }

    /// <summary>
    /// Staff confirmed that the lead agreed to be messaged on WhatsApp when they sent the first message to a lead who had not
    /// written to us (the consent Meta asks for): when, and who. Null when never asked.
    /// </summary>
    public DateTimeOffset? WhatsAppConsentAt { get; set; }

    public Guid? WhatsAppConsentByUserId { get; set; }

    /// <summary>The search that is running should end in an automatic WhatsApp reply (set by an inbound message).</summary>
    public bool AutoReplyPending { get; set; }

    public LeadSearchState SearchState { get; set; }

    /// <summary>Why the last search failed ("budget_exceeded", "provider_error"...).</summary>
    public string? SearchError { get; set; }

    /// <summary>What was understood from the lead's latest request (<see cref="LeadWants"/> as JSON); null until a search is done.</summary>
    public string? WantsJson { get; set; }

    /// <summary>The reply BaytReel drafted for the lead's latest request, in the lead's language. Staff edit and send it themselves.</summary>
    public string? DraftText { get; set; }

    /// <summary>Why there is no draft ("budget_exceeded", "check_failed"...); the matches are still shown.</summary>
    public string? DraftError { get; set; }
}

/// <summary>What a lead is looking for, as read from their words. Anything they didn't say is null.</summary>
/// <param name="DealType">"sale" or "rent".</param>
/// <param name="Category">The kind of property in English ("Apartment").</param>
/// <param name="Area">The area, in English letters.</param>
/// <param name="MaxPrice">Whole US dollars.</param>
/// <param name="Bedrooms">The bedrooms wanted; the lowest number when <paramref name="BedroomsMax"/> is set.</param>
/// <param name="BedroomsMax">The highest number accepted when the lead named a range ("2 or 3"); null for an exact number.</param>
/// <param name="Unrestricted">Fields the lead explicitly has no preference about; distinct from unknown fields.</param>
public sealed record LeadWants(string? DealType, string? Category, string? Area, long? MaxPrice, int? Bedrooms, int? BedroomsMax = null, string[]? Unrestricted = null)
{
    public bool IsUnrestricted(string field) => Unrestricted?.Contains(field, StringComparer.Ordinal) == true;
}

/// <summary>One property the search found for a lead, in the order it should be shown. The listing itself stays the agency's data.</summary>
public class LeadMatch : ITenantOwned
{
    public Guid AgencyId { get; set; }

    public Guid Id { get; set; }

    public Guid LeadId { get; set; }

    public Guid ListingId { get; set; }

    public int Position { get; set; }
}

/// <summary>One thing the lead said, or one thing the team answered. Untrusted text: shown as text only.</summary>
public class LeadMessage : ITenantOwned
{
    public Guid AgencyId { get; set; }

    public Guid Id { get; set; }

    public Guid LeadId { get; set; }

    public MessageSide Side { get; set; }

    public required string Text { get; set; }

    /// <summary>The team member who logged it; null when it came in on WhatsApp or BaytReel sent it itself.</summary>
    public Guid? CreatedByUserId { get; set; }

    /// <summary>The channel's own id for the message (WhatsApp's), so one message is never stored twice.</summary>
    public string? ExternalId { get; set; }

    /// <summary>BaytReel wrote and sent it without a person (the automatic list or hand-off notice).</summary>
    public bool Automated { get; set; }

    /// <summary>The first message of a new session with the same lead (after a closed deal or a long silence): staff see a divider before it.</summary>
    public bool NewSession { get; set; }

    /// <summary>The lead's voice note, turned into this text (the audio is never kept).</summary>
    public bool Transcribed { get; set; }

    /// <summary>
    /// Sent as the agency's approved first-contact template, because the lead had not written to us in the last 24 hours:
    /// <see cref="Text"/> travels inside the template, on one line.
    /// </summary>
    public bool IsTemplate { get; set; }

    /// <summary>The one message confirming an opt-out: it may be sent although the lead has opted out.</summary>
    public bool ConfirmsOptOut { get; set; }

    /// <summary>For a listing card: where its button opens (the listing's page on the agency's website). <see cref="MediaUrl"/> is its photo and <see cref="Text"/> its body.</summary>
    public string? ButtonUrl { get; set; }

    /// <summary>The button's words ("View listing").</summary>
    public string? ButtonLabel { get; set; }

    /// <summary>A photo to send instead of text (the listing's own photo link); <see cref="Text"/> is then its caption.</summary>
    public string? MediaUrl { get; set; }

    /// <summary>For a message BaytReel was to send: why sending failed; null while it is waiting or after it went out.</summary>
    public string? SendError { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

public class LeadConfiguration : IEntityTypeConfiguration<Lead>
{
    public const int NameMaxLength = 120;

    public const int NoteMaxLength = 2000;

    public const int DraftMaxLength = 2000;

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
        builder.Property(l => l.SearchState).HasConversion<string>().HasMaxLength(20);
        builder.Property(l => l.SearchError).HasMaxLength(60);
        builder.Property(l => l.HandOffReason).HasMaxLength(40);
        builder.Property(l => l.AgentAlertStatus).HasMaxLength(30);
        builder.Property(l => l.AgentAlertName).HasMaxLength(60);
        builder.Property(l => l.OwnerAgentCode).HasMaxLength(20);
        builder.Property(l => l.WantsJson).HasColumnType("jsonb");
        builder.Property(l => l.DraftText).HasMaxLength(2000);
        builder.Property(l => l.DraftError).HasMaxLength(60);
    }
}

public class LeadMatchConfiguration : IEntityTypeConfiguration<LeadMatch>
{
    public void Configure(EntityTypeBuilder<LeadMatch> builder)
    {
        builder.ToTable("lead_matches");
        builder.HasKey(m => m.Id);
        builder.HasIndex(m => new { m.AgencyId, m.LeadId, m.Position });
        builder.HasOne<Lead>().WithMany().HasForeignKey(m => new { m.AgencyId, m.LeadId })
            .HasPrincipalKey(l => new { l.AgencyId, l.Id }).OnDelete(DeleteBehavior.Cascade);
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
        builder.Property(m => m.ExternalId).HasMaxLength(200);
        builder.Property(m => m.SendError).HasMaxLength(60);
        builder.Property(m => m.MediaUrl).HasMaxLength(1000);
        builder.Property(m => m.ButtonUrl).HasMaxLength(1000);
        builder.Property(m => m.ButtonLabel).HasMaxLength(40);
        builder.HasIndex(m => new { m.AgencyId, m.ExternalId }).IsUnique().HasFilter("external_id IS NOT NULL");
    }
}
