using System.ComponentModel.DataAnnotations;

namespace BaytReel.Core.Features.Auth;

public sealed class OtpOptions
{
    public const string SectionName = "Otp";

    /// <summary>"Log" (development: writes the code to the log) or "WhatsApp" (Cloud API authentication template).</summary>
    [Required]
    public string Sender { get; set; } = OtpSenders.WhatsApp;

    /// <summary>Secret key for hashing codes (HMAC-SHA256). At least 32 characters; set from the environment in production.</summary>
    [Required, MinLength(32)]
    public string HashKey { get; set; } = "";

    public TimeSpan CodeLifetime { get; set; } = TimeSpan.FromMinutes(5);

    [Range(1, 20)]
    public int MaxAttempts { get; set; } = 5;

    public TimeSpan ResendCooldown { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Codes one phone can receive per <see cref="SendWindow"/>.</summary>
    [Range(1, 100)]
    public int MaxSendsPerWindow { get; set; } = 5;

    public TimeSpan SendWindow { get; set; } = TimeSpan.FromHours(1);

    /// <summary>Sign-in requests one IP address can make per <see cref="IpWindow"/>.</summary>
    [Range(1, 10_000)]
    public int IpPermitLimit { get; set; } = 20;

    public TimeSpan IpWindow { get; set; } = TimeSpan.FromMinutes(15);
}

public static class OtpSenders
{
    public const string Log = "Log";
    public const string WhatsApp = "WhatsApp";
}
