using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using BaytReel.Assistant.Data;
using BaytReel.Core.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BaytReel.Assistant.WhatsApp;

public sealed class WhatsAppOptions
{
    public const string SectionName = "Assistant:WhatsApp";

    /// <summary>Meta's Graph API, with its version.</summary>
    public string GraphBaseUrl { get; set; } = "https://graph.facebook.com/v21.0";

    /// <summary>The public address of the API, for the webhook address agencies give Meta; the request's own address when empty.</summary>
    public string? PublicBaseUrl { get; set; }

    /// <summary>The name of the approved template that alerts an agent about a lead (docs/assistant-plan.md, agent alerts).</summary>
    public string AgentAlertTemplate { get; set; } = "agent_lead_alert";

    /// <summary>The language the template was approved in.</summary>
    public string AgentAlertLanguage { get; set; } = "en";

    /// <summary>
    /// The approved template for the first message to a lead who has not written to us (docs/assistant-plan.md, "First message").
    /// Approved in English (<c>en</c>) and Arabic (<c>ar</c>) under this one name.
    /// </summary>
    public string FirstMessageTemplate { get; set; } = "lead_first_message";

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(20);
}

/// <summary>
/// Sends through Meta's official WhatsApp Cloud API, from the agency's own connected number. The token is decrypted
/// only here and never logged. Free-form text only: callers send it inside the 24-hour window after the lead wrote.
/// </summary>
public sealed class WhatsAppCloudChannel(
    AssistantDbContext assistant, SecretProtector secrets, IHttpClientFactory httpClients, IOptions<WhatsAppOptions> options) : IMessagingChannel
{
    public const string HttpClientName = "whatsapp-cloud";

    public Task<string> SendTextAsync(string to, string text, CancellationToken cancellationToken) =>
        SendAsync(to, "text", new { body = text, preview_url = true }, cancellationToken);

    /// <summary>An interactive "call to action" message: header photo, body and one URL button (Cloud API <c>cta_url</c>).</summary>
    public Task<string> SendCardAsync(string to, string? imageUrl, string body, string buttonLabel, string buttonUrl, CancellationToken cancellationToken)
    {
        var interactive = new Dictionary<string, object>
        {
            ["type"] = "cta_url",
            ["body"] = new { text = body.Length <= 1024 ? body : body[..1024] },
            ["action"] = new { name = "cta_url", parameters = new { display_text = buttonLabel.Length <= 20 ? buttonLabel : buttonLabel[..20], url = buttonUrl } },
        };
        if (!string.IsNullOrEmpty(imageUrl))
        {
            interactive["header"] = new { type = "image", image = new { link = imageUrl } };
        }

        return SendAsync(to, "interactive", interactive, cancellationToken);
    }

    public Task<string> SendCarouselAsync(string to, string body, IReadOnlyList<CarouselCard> cards, string idempotencyKey, CancellationToken cancellationToken) =>
        SendAsync(to, "interactive", CarouselPayload.Build(body, cards), cancellationToken);

    public Task<string> SendVisitPickerAsync(string to, string body, string button, IReadOnlyList<CarouselVisitOption> choices, CancellationToken cancellationToken) =>
        SendAsync(to, "interactive", CarouselPayload.BuildVisitPicker(body, button, choices), cancellationToken);

    public Task<string> SendTemplateAsync(string to, string templateName, string language, IReadOnlyList<string> bodyParams, CancellationToken cancellationToken) =>
        SendAsync(
            to,
            "template",
            new Dictionary<string, object>
            {
                ["name"] = templateName,
                ["language"] = new { code = language },
                ["components"] = new object[]
                {
                    new { type = "body", parameters = bodyParams.Select(p => new { type = "text", text = p }).ToArray() },
                },
            },
            cancellationToken);

    public Task<string> SendImageAsync(string to, string imageUrl, string? caption, CancellationToken cancellationToken) =>
        SendAsync(to, "image", string.IsNullOrWhiteSpace(caption) ? new { link = imageUrl } : new { link = imageUrl, caption }, cancellationToken);

    /// <summary>Two calls: the media id gives a short-lived address, and the file is fetched from it with the same token.</summary>
    public async Task<InboundMedia?> DownloadMediaAsync(string mediaId, int maxBytes, CancellationToken cancellationToken)
    {
        var account = await assistant.WhatsAppAccounts.AsNoTracking().SingleOrDefaultAsync(cancellationToken)
            ?? throw new ChannelSendException("not_connected", false, "WhatsApp isn't connected.");
        var token = secrets.Unprotect(account.AccessTokenProtected);
        var settings = options.Value;
        var client = httpClients.CreateClient(HttpClientName);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(settings.Timeout);
        try
        {
            using var lookup = new HttpRequestMessage(HttpMethod.Get, $"{settings.GraphBaseUrl.TrimEnd('/')}/{Uri.EscapeDataString(mediaId)}");
            lookup.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var lookupResponse = await client.SendAsync(lookup, timeout.Token);
            if (!lookupResponse.IsSuccessStatusCode)
            {
                return null;
            }

            using var info = JsonDocument.Parse(await lookupResponse.Content.ReadAsStringAsync(timeout.Token));
            if (!info.RootElement.TryGetProperty("url", out var urlElement) || urlElement.GetString() is not { } url
                || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
                || (info.RootElement.TryGetProperty("file_size", out var size) && size.TryGetInt64(out var bytes) && bytes > maxBytes))
            {
                return null;
            }

            using var file = new HttpRequestMessage(HttpMethod.Get, uri);
            file.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var fileResponse = await client.SendAsync(file, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!fileResponse.IsSuccessStatusCode || fileResponse.Content.Headers.ContentLength > maxBytes)
            {
                return null;
            }

            var content = await fileResponse.Content.ReadAsByteArrayAsync(timeout.Token);
            return content.Length > maxBytes ? null : new InboundMedia(content, fileResponse.Content.Headers.ContentType?.MediaType ?? "audio/ogg");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    public async Task SendTypingAsync(string inboundMessageId, string? providerConversationId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(inboundMessageId)) return;
        var account = await assistant.WhatsAppAccounts.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (account is null) return;
        var settings = options.Value;
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{settings.GraphBaseUrl.TrimEnd('/')}/{Uri.EscapeDataString(account.PhoneNumberId)}/messages")
        {
            Content = new StringContent(JsonSerializer.Serialize(new
            {
                messaging_product = "whatsapp",
                status = "read",
                message_id = inboundMessageId,
                typing_indicator = new { type = "text" },
            }), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secrets.Unprotect(account.AccessTokenProtected));
        using var response = await httpClients.CreateClient(HttpClientName).SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new ChannelSendException("typing_rejected", false, $"WhatsApp answered {(int)response.StatusCode}.");
    }

    private async Task<string> SendAsync(string to, string type, object content, CancellationToken cancellationToken)
    {
        var account = await assistant.WhatsAppAccounts.AsNoTracking().SingleOrDefaultAsync(cancellationToken)
            ?? throw new ChannelSendException("not_connected", false, "WhatsApp isn't connected.");
        var settings = options.Value;
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{settings.GraphBaseUrl.TrimEnd('/')}/{Uri.EscapeDataString(account.PhoneNumberId)}/messages")
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new Dictionary<string, object>
                {
                    ["messaging_product"] = "whatsapp",
                    ["to"] = to.TrimStart('+'),
                    ["type"] = type,
                    [type] = content,
                }),
                Encoding.UTF8,
                "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secrets.Unprotect(account.AccessTokenProtected));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(settings.Timeout);
        HttpResponseMessage response;
        try
        {
            response = await httpClients.CreateClient(HttpClientName).SendAsync(request, timeout.Token);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new ChannelSendException("unavailable", true, "WhatsApp couldn't be reached.");
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                // 429 and 5xx are worth another try; 4xx (bad token, number not allowed, window closed) are not.
                var transient = (int)response.StatusCode is 429 or >= 500;
                throw new ChannelSendException(transient ? "unavailable" : "rejected", transient, $"WhatsApp answered {(int)response.StatusCode}.");
            }

            using var json = JsonDocument.Parse(body);
            return json.RootElement.TryGetProperty("messages", out var messages) && messages.ValueKind == JsonValueKind.Array && messages.GetArrayLength() > 0
                && messages[0].TryGetProperty("id", out var id) && id.GetString() is { Length: > 0 } wamid
                ? wamid
                : throw new ChannelSendException("rejected", false, "WhatsApp gave no message id.");
        }
    }
}
