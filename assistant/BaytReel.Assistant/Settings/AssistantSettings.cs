using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BaytReel.Assistant.Settings;

/// <summary>One weekday's opening hours, "09:00" to "18:00"; both null when the office is closed that day.</summary>
public sealed record OfficeDay(string Day, string? Open, string? Close);

/// <summary>A lead who asks about <paramref name="Area"/> goes to this team member.</summary>
public sealed record AreaRule(string Area, Guid UserId);

/// <summary>An agent who is told on WhatsApp when a lead of theirs needs a person. Agents never sign in; the agency lists their REF code and phone.</summary>
/// <param name="Code">The agent code inside the REF (uppercase).</param>
/// <param name="Phone">E.164.</param>
/// <param name="OptedOut">The agent replied STOP from this number: no alerts until they send START.</param>
public sealed record AgentContact(string Code, string? Name, string Phone, bool OptedOut = false);

/// <summary>
/// How the agency wants the Assistant to behave (docs/assistant-plan.md, step 5): the words around replies, office
/// hours, who follows leads up, and whether BaytReel answers WhatsApp leads on its own. One row per agency.
/// </summary>
public class AssistantSettings : ITenantOwned
{
    public Guid AgencyId { get; set; }

    /// <summary>A line before every drafted reply ("Hello,"); staff-written, never changed by the model.</summary>
    public string? Greeting { get; set; }

    /// <summary>A line after every drafted reply ("Best regards, Demo Realty").</summary>
    public string? Signoff { get; set; }

    /// <summary>What the Assistant calls itself when a lead asks its name; <see cref="DefaultAssistantName"/> when empty.</summary>
    public string? AssistantName { get; set; }

    /// <summary>A short, neutral first name (no brand word in it).</summary>
    public const string DefaultAssistantName = "Nour";

    /// <summary>"auto" (the lead's language), "ar" or "en".</summary>
    public string ReplyLanguage { get; set; } = "auto";

    /// <summary>The week as <see cref="OfficeDay"/>s, JSON; empty means no hours are set (always open).</summary>
    public string OfficeHoursJson { get; set; } = "[]";

    /// <summary>IANA time zone the hours are in.</summary>
    public string TimeZone { get; set; } = "Asia/Beirut";

    /// <summary>Told to a lead who asks for a person while the office is closed; BaytReel's own wording when empty.</summary>
    public string? OutOfHoursEn { get; set; }

    public string? OutOfHoursAr { get; set; }

    /// <summary>Told to a lead when a person takes over (a visit, a question BaytReel doesn't answer); BaytReel's own wording when empty.</summary>
    public string? HandoffEn { get; set; }

    public string? HandoffAr { get; set; }

    /// <summary>On WhatsApp, answer a lead's first request on its own with the matching list. Off until the admin turns it on.</summary>
    public bool AutoReply { get; set; }

    /// <summary>Agent code in the REF (the <c>agent</c> group of the REF pattern) to the team member, JSON object.</summary>
    public string AgentCodesJson { get; set; } = "{}";

    public string AreaRulesJson { get; set; } = "[]";

    /// <summary>The agents to alert on WhatsApp (<see cref="AgentContact"/>s as JSON).</summary>
    public string AgentsJson { get; set; } = "[]";

    /// <summary>The office number that is alerted when a lead's REF names no listed agent; empty means the lead only waits in the shared list.</summary>
    public string? AlertPhone { get; set; }

    /// <summary>The office number replied STOP.</summary>
    public bool AlertPhoneOptedOut { get; set; }

    /// <summary>When no rule fits, give the lead to the team member with the fewest open leads.</summary>
    public bool RoundRobin { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

public class AssistantSettingsConfiguration : IEntityTypeConfiguration<AssistantSettings>
{
    public const int LineMaxLength = 200;

    public const int NameMaxLength = 40;

    public const int MessageMaxLength = 500;

    public void Configure(EntityTypeBuilder<AssistantSettings> builder)
    {
        builder.ToTable("assistant_settings");
        builder.HasKey(s => s.AgencyId);
        builder.Property(s => s.AgencyId).ValueGeneratedNever();
        builder.Property(s => s.Greeting).HasMaxLength(LineMaxLength);
        builder.Property(s => s.Signoff).HasMaxLength(LineMaxLength);
        builder.Property(s => s.AssistantName).HasMaxLength(NameMaxLength);
        builder.Property(s => s.ReplyLanguage).HasMaxLength(4);
        builder.Property(s => s.OfficeHoursJson).HasColumnType("jsonb");
        builder.Property(s => s.TimeZone).HasMaxLength(60);
        builder.Property(s => s.OutOfHoursEn).HasMaxLength(MessageMaxLength);
        builder.Property(s => s.OutOfHoursAr).HasMaxLength(MessageMaxLength);
        builder.Property(s => s.HandoffEn).HasMaxLength(MessageMaxLength);
        builder.Property(s => s.HandoffAr).HasMaxLength(MessageMaxLength);
        builder.Property(s => s.AgentCodesJson).HasColumnType("jsonb");
        builder.Property(s => s.AreaRulesJson).HasColumnType("jsonb");
        builder.Property(s => s.AgentsJson).HasColumnType("jsonb");
        builder.Property(s => s.AlertPhone).HasMaxLength(20);
    }
}
