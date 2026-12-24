using Microsoft.Extensions.Configuration;

namespace BaytReel.Studio.Social.Share;

/// <summary>
/// Platform-wide settings for sharing posts to Facebook and Instagram through Zernio (<c>Studio:Social</c>). The key and the webhook
/// secret come from server configuration, never from code or the database. When a value is left empty the WhatsApp settings of the same
/// Zernio account (<c>Assistant:Zernio</c>) are used, so one Zernio key can serve both products.
/// </summary>
public sealed class SocialShareOptions
{
    public const string SectionName = "Studio:Social";

    /// <summary>Zernio's API key (<c>sk_...</c>). Empty means sharing is not configured.</summary>
    public string? ApiKey { get; set; }

    /// <summary>The secret Zernio signs this module's webhook deliveries with.</summary>
    public string? WebhookSecret { get; set; }

    /// <summary>Zernio's API (v2: v1 is legacy and gets no new features).</summary>
    public string ApiBaseUrl { get; set; } = "https://api.zernio.com/v2";

    /// <summary>The address of the web app; the connect link only sends people back here.</summary>
    public string? WebBaseUrl { get; set; }

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

    public bool Configured => !string.IsNullOrWhiteSpace(ApiKey);

    public bool CanConnect => Configured && !string.IsNullOrWhiteSpace(WebBaseUrl);

    /// <summary>Fills what is empty from the WhatsApp-through-Zernio settings.</summary>
    public static void FillFromAssistant(SocialShareOptions options, IConfiguration configuration)
    {
        options.ApiKey = Pick(options.ApiKey, configuration["Assistant:Zernio:ApiKey"]);
        options.WebhookSecret = Pick(options.WebhookSecret, configuration["Assistant:Zernio:WebhookSecret"]);
        options.WebBaseUrl = Pick(options.WebBaseUrl, configuration["Assistant:Zernio:WebBaseUrl"]);
    }

    private static string? Pick(string? own, string? fallback) => string.IsNullOrWhiteSpace(own) ? fallback : own;
}
