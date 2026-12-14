using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BaytReel.Core.Features.Agencies;

/// <summary>An agent who is told on WhatsApp when a lead of theirs needs a person. Agents never sign in; the agency lists their REF code and phone.</summary>
/// <param name="Code">The agent code inside the REF (uppercase).</param>
/// <param name="Phone">E.164.</param>
/// <param name="OptedOut">The agent replied STOP from this number: no alerts until they send START. Set by the server, never by the client.</param>
public sealed record AgentContact(string Code, string? Name, string Phone, bool OptedOut = false);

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

    /// <summary>The agents products alert (<see cref="AgentContact"/>s as JSON).</summary>
    public string AgentsJson { get; set; } = "[]";

    /// <summary>The office number alerted when a REF names no listed agent; empty means nobody is.</summary>
    public string? AlertPhone { get; set; }

    /// <summary>The office alert number replied STOP.</summary>
    public bool AlertPhoneOptedOut { get; set; }

    public const int MaxAgents = 100;

    public IReadOnlyList<AgentContact> Agents() =>
        System.Text.Json.JsonSerializer.Deserialize<List<AgentContact>>(AgentsJson, BaytReel.Core.Common.JsonDefaults.Options) ?? [];

    public void SetAgents(IEnumerable<AgentContact> agents) =>
        AgentsJson = System.Text.Json.JsonSerializer.Serialize(agents, BaytReel.Core.Common.JsonDefaults.Options);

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
        builder.Property(p => p.AgentsJson).HasColumnType("jsonb");
        builder.Property(p => p.AlertPhone).HasMaxLength(20);
    }
}
