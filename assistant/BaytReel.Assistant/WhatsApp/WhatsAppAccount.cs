using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BaytReel.Assistant.WhatsApp;

/// <summary>
/// An agency's own WhatsApp Business number, connected by hand through Meta's official Cloud API (docs/assistant-plan.md,
/// step 6). The access token and app secret are stored encrypted and never returned. One row per agency.
/// </summary>
public class WhatsAppAccount : ITenantOwned
{
    public Guid AgencyId { get; set; }

    /// <summary>Meta's id of the phone number messages are sent from and received on.</summary>
    public required string PhoneNumberId { get; set; }

    public string? BusinessAccountId { get; set; }

    /// <summary>The system user's access token, protected (Data Protection).</summary>
    public required string AccessTokenProtected { get; set; }

    /// <summary>The Meta app's secret, protected; every webhook call is signed with it.</summary>
    public required string AppSecretProtected { get; set; }

    /// <summary>The words the agency types into Meta when it adds the webhook; random, made by BaytReel.</summary>
    public required string VerifyToken { get; set; }

    /// <summary>The random key in this agency's webhook address.</summary>
    public required string WebhookKey { get; set; }

    /// <summary>When Meta last confirmed the webhook address.</summary>
    public DateTimeOffset? WebhookVerifiedAt { get; set; }

    /// <summary>When a message from a lead last arrived.</summary>
    public DateTimeOffset? LastInboundAt { get; set; }

    /// <summary>When Meta's servers last called the webhook (any outcome).</summary>
    public DateTimeOffset? LastWebhookAt { get; set; }

    /// <summary>How the last call ended: <c>accepted</c> or <c>bad_signature</c>.</summary>
    public string? LastWebhookResult { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

public class WhatsAppAccountConfiguration : IEntityTypeConfiguration<WhatsAppAccount>
{
    public void Configure(EntityTypeBuilder<WhatsAppAccount> builder)
    {
        builder.ToTable("whatsapp_accounts");
        builder.HasKey(a => a.AgencyId);
        builder.Property(a => a.AgencyId).ValueGeneratedNever();
        builder.Property(a => a.PhoneNumberId).HasMaxLength(40);
        builder.Property(a => a.BusinessAccountId).HasMaxLength(40);
        builder.Property(a => a.AccessTokenProtected).HasMaxLength(2000);
        builder.Property(a => a.AppSecretProtected).HasMaxLength(1000);
        builder.Property(a => a.VerifyToken).HasMaxLength(64);
        builder.Property(a => a.WebhookKey).HasMaxLength(64);
        builder.Property(a => a.LastWebhookResult).HasMaxLength(40);
    }
}
