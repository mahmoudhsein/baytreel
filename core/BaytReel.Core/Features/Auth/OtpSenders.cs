using System.ComponentModel.DataAnnotations;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using BaytReel.Core.Common;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BaytReel.Core.Features.Auth;

public interface IOtpSender
{
    /// <param name="phoneNumber">E.164 number.</param>
    /// <param name="language">"en", "ar" or "fr": the language of the message.</param>
    Task SendAsync(string phoneNumber, string code, string language, CancellationToken cancellationToken);
}

/// <summary>Thrown when a code could not be delivered; the endpoint answers 502.</summary>
public sealed class OtpDeliveryException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Development only: writes the code to the log instead of sending it.</summary>
public sealed class LogOtpSender(ILogger<LogOtpSender> logger) : IOtpSender
{
    public Task SendAsync(string phoneNumber, string code, string language, CancellationToken cancellationToken)
    {
        // Development only (refused in production): the code is the point of this sender.
        logger.LogWarning("DEV OTP for {PhoneNumber}: {Code}", phoneNumber, code);
        return Task.CompletedTask;
    }
}

public sealed class WhatsAppOptions
{
    public const string SectionName = "WhatsApp";

    public string GraphApiBaseUrl { get; set; } = "https://graph.facebook.com";

    public string GraphApiVersion { get; set; } = "v23.0";

    /// <summary>WhatsApp Business phone number id (not the phone number itself).</summary>
    [Required]
    public string PhoneNumberId { get; set; } = "";

    /// <summary>System user access token with whatsapp_business_messaging permission.</summary>
    [Required]
    public string AccessToken { get; set; } = "";

    /// <summary>Name of the approved authentication template with a copy-code button.</summary>
    [Required]
    public string AuthTemplateName { get; set; } = "";

    /// <summary>App language → template language code. The template must be approved in each language.</summary>
    public Dictionary<string, string> TemplateLanguages { get; set; } = new()
    {
        [Languages.English] = "en",
        [Languages.Arabic] = "ar",
        [Languages.French] = "fr",
    };
}

/// <summary>
/// Sends the code with an authentication template through the official WhatsApp Cloud API.
/// BaytReel's own number; Meta charges per authentication message.
/// </summary>
public sealed class WhatsAppOtpSender(HttpClient http, IOptions<WhatsAppOptions> options, ILogger<WhatsAppOtpSender> logger) : IOtpSender
{
    private readonly WhatsAppOptions _options = options.Value;

    public async Task SendAsync(string phoneNumber, string code, string language, CancellationToken cancellationToken)
    {
        var templateLanguage = _options.TemplateLanguages.GetValueOrDefault(language)
            ?? _options.TemplateLanguages[Languages.English];

        // Authentication templates take the code twice: in the body and in the copy-code button.
        var payload = new
        {
            messaging_product = "whatsapp",
            to = phoneNumber.TrimStart('+'),
            type = "template",
            template = new
            {
                name = _options.AuthTemplateName,
                language = new { code = templateLanguage },
                components = new object[]
                {
                    new { type = "body", parameters = new[] { new { type = "text", text = code } } },
                    new { type = "button", sub_type = "url", index = "0", parameters = new[] { new { type = "text", text = code } } },
                },
            },
        };

        var url = $"{_options.GraphApiBaseUrl.TrimEnd('/')}/{_options.GraphApiVersion}/{_options.PhoneNumberId}/messages";
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(payload) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.AccessToken);

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            throw new OtpDeliveryException("WhatsApp Cloud API could not be reached.", ex);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                // The response body never contains the code, so it is safe to log.
                var body = await response.Content.ReadAsStringAsync(cancellationToken);
                logger.LogError("WhatsApp OTP send failed with {StatusCode}: {Body}", (int)response.StatusCode, body);
                throw new OtpDeliveryException($"WhatsApp Cloud API returned {(int)response.StatusCode}.");
            }
        }
    }
}
