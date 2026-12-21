using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BaytReel.Assistant.WhatsApp;

/// <summary>
/// An agency's WhatsApp number connected through Zernio (the provider that holds the Meta connection). The API key and the
/// webhook secret are platform-wide server configuration (<see cref="ZernioOptions"/>), so this row holds no secret: only the
/// Zernio account id that Zernio's webhook names and that sends are addressed to. One row per agency.
/// </summary>
public class ZernioAccount : ITenantOwned
{
    public Guid AgencyId { get; set; }

    /// <summary>Zernio's id for the connected WhatsApp account. Also the key of the agency's <c>zernio</c> channel route.</summary>
    public required string ZernioAccountId { get; set; }

    /// <summary>The number as shown to the admin (E.164); informational only.</summary>
    public string? PhoneNumber { get; set; }

    /// <summary>When a message from a lead last arrived.</summary>
    public DateTimeOffset? LastInboundAt { get; set; }

    /// <summary>When Zernio last called the webhook for this account.</summary>
    public DateTimeOffset? LastWebhookAt { get; set; }

    /// <summary>How the last call ended: <c>accepted</c> or <c>ignored</c> (an event BaytReel does not use).</summary>
    public string? LastWebhookResult { get; set; }

    /// <summary>The field names of the last message Zernio delivered (never their values), so an unreadable message can be traced.</summary>
    public string? LastPayloadShape { get; set; }

    /// <summary>When BaytReel last tried to send through Zernio.</summary>
    public DateTimeOffset? LastSendAt { get; set; }

    /// <summary>How it ended: <c>sent</c>, or <c>failed:&lt;http status&gt;:&lt;Zernio's error code&gt;</c>. Never a message text or a number.</summary>
    public string? LastSendResult { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

public class ZernioAccountConfiguration : IEntityTypeConfiguration<ZernioAccount>
{
    public void Configure(EntityTypeBuilder<ZernioAccount> builder)
    {
        builder.ToTable("zernio_accounts");
        builder.HasKey(a => a.AgencyId);
        builder.Property(a => a.AgencyId).ValueGeneratedNever();
        builder.Property(a => a.ZernioAccountId).IsRequired().HasMaxLength(64);
        builder.Property(a => a.PhoneNumber).HasMaxLength(20);
        builder.Property(a => a.LastWebhookResult).HasMaxLength(40);
        builder.Property(a => a.LastSendResult).HasMaxLength(100);
        builder.Property(a => a.LastPayloadShape).HasMaxLength(300);
    }
}
