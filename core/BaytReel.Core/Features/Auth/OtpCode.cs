using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace BaytReel.Core.Features.Auth;

/// <summary>
/// The current one-time code for a phone number, plus the counters used to rate-limit sends.
/// One row per phone; a new request replaces the code but keeps the send window. Platform table:
/// only the platform role can read it.
/// </summary>
public class OtpCode
{
    public required string PhoneNumber { get; set; }

    /// <summary>HMAC of the code; null when there is no active code (used or never sent).</summary>
    public string? CodeHash { get; set; }

    public DateTimeOffset ExpiresAt { get; set; }

    public int Attempts { get; set; }

    public DateTimeOffset LastSentAt { get; set; }

    public DateTimeOffset SendWindowStartedAt { get; set; }

    public int SendsInWindow { get; set; }

    /// <summary>PostgreSQL xmin; stops parallel guesses from bypassing the attempt limit.</summary>
    public uint Version { get; set; }
}

public class OtpCodeConfiguration : IEntityTypeConfiguration<OtpCode>
{
    public void Configure(EntityTypeBuilder<OtpCode> builder)
    {
        builder.HasKey(o => o.PhoneNumber);
        builder.Property(o => o.PhoneNumber).HasMaxLength(16);
        builder.Property(o => o.CodeHash).HasMaxLength(64);
        builder.Property(o => o.Version).IsRowVersion();
    }
}
