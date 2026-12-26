using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using BaytReel.Assistant.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BaytReel.Assistant.WhatsApp;

/// <summary>
/// Platform-wide Zernio settings (<c>Assistant:Zernio</c>). The API key and the webhook secret come from server configuration
/// (an environment variable or a secret store), never from code, the database or a chat.
/// </summary>
public sealed class ZernioOptions
{
    public const string SectionName = "Assistant:Zernio";

    /// <summary>Zernio's API key (<c>sk_...</c>). Empty means Zernio is not configured.</summary>
    public string? ApiKey { get; set; }

    /// <summary>The secret Zernio signs every webhook delivery with (the <c>secret</c> given when the webhook was created).</summary>
    public string? WebhookSecret { get; set; }

    /// <summary>The API used to send messages and read media.</summary>
    public string ApiBaseUrl { get; set; } = "https://api.zernio.com/v2";

    /// <summary>The API that starts a WhatsApp connection (the connect flow is documented under v1).</summary>
    public string ConnectBaseUrl { get; set; } = "https://api.zernio.com/v1";

    /// <summary>The Zernio profile the agencies' WhatsApp accounts are connected under.</summary>
    public string? ProfileId { get; set; }

    /// <summary>The address of the web app; the connect link only sends the admin back here.</summary>
    public string? WebBaseUrl { get; set; }

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(20);

    public bool Configured => !string.IsNullOrWhiteSpace(ApiKey);
}

/// <summary>
/// Sends and fetches through Zernio's API, for the agency's connected WhatsApp account. The key is read only here and never
/// logged. Free-form text only goes inside the 24-hour window after the lead wrote; templates start anything else.
/// </summary>
public sealed class ZernioChannel(AssistantDbContext assistant, IHttpClientFactory httpClients, IOptions<ZernioOptions> options, TimeProvider time) : IMessagingChannel
{
    public const string HttpClientName = "zernio";

    public Task<string> SendTextAsync(string to, string text, CancellationToken cancellationToken) =>
        SendAsync(to, new Dictionary<string, object> { ["message"] = text }, cancellationToken);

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

        return SendAsync(to, new Dictionary<string, object> { ["interactive"] = interactive }, cancellationToken);
    }

    public Task<string> SendCarouselAsync(string to, string body, IReadOnlyList<CarouselCard> cards, string idempotencyKey, CancellationToken cancellationToken) =>
        SendAsync(to, new Dictionary<string, object> { ["interactive"] = CarouselPayload.Build(body, cards) }, cancellationToken, idempotencyKey);

    public Task<string> SendTemplateAsync(string to, string templateName, string language, IReadOnlyList<string> bodyParams, CancellationToken cancellationToken) =>
        SendAsync(
            to,
            new Dictionary<string, object>
            {
                ["template"] = new
                {
                    elements = new[]
                    {
                        new
                        {
                            name = templateName,
                            language,
                            components = new object[] { new { type = "body", parameters = bodyParams.Select(p => new { type = "text", text = p }).ToArray() } },
                        },
                    },
                },
            },
            cancellationToken);

    public Task<string> SendImageAsync(string to, string imageUrl, string? caption, CancellationToken cancellationToken)
    {
        var content = new Dictionary<string, object> { ["attachmentUrl"] = imageUrl, ["attachmentType"] = "image" };
        if (!string.IsNullOrWhiteSpace(caption))
        {
            content["message"] = caption;
        }

        return SendAsync(to, content, cancellationToken);
    }

    /// <summary>
    /// <paramref name="mediaId"/> is the address Zernio gave for the attachment in its webhook (it needs the API key) or a bare
    /// media id. The key is only ever sent to Zernio's own host.
    /// </summary>
    public async Task<InboundMedia?> DownloadMediaAsync(string mediaId, int maxBytes, CancellationToken cancellationToken)
    {
        var account = await assistant.ZernioAccounts.AsNoTracking().SingleOrDefaultAsync(cancellationToken)
            ?? throw new ChannelSendException("not_connected", false, "WhatsApp isn't connected.");
        var settings = options.Value;
        var api = new Uri(settings.ApiBaseUrl.TrimEnd('/') + "/");
        Uri uri;
        if (Uri.TryCreate(mediaId, UriKind.Absolute, out var absolute))
        {
            if (absolute.Scheme != Uri.UriSchemeHttps || !string.Equals(absolute.Host, api.Host, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            uri = absolute;
        }
        else
        {
            uri = new Uri(api, $"channels/whatsapp/{Uri.EscapeDataString(account.ZernioAccountId)}/media/{Uri.EscapeDataString(mediaId)}");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(settings.Timeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Authorization = Bearer(settings);
            using var response = await httpClients.CreateClient(HttpClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > maxBytes)
            {
                return null;
            }

            var content = await response.Content.ReadAsByteArrayAsync(timeout.Token);
            return content.Length > maxBytes ? null : new InboundMedia(content, response.Content.Headers.ContentType?.MediaType ?? "audio/ogg");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private static AuthenticationHeaderValue Bearer(ZernioOptions settings) =>
        string.IsNullOrWhiteSpace(settings.ApiKey)
            ? throw new ChannelSendException("not_connected", false, "Zernio isn't configured on this server.")
            : new AuthenticationHeaderValue("Bearer", settings.ApiKey);

    private async Task<string> SendAsync(string to, Dictionary<string, object> content, CancellationToken cancellationToken, string? idempotencyKey = null)
    {
        var account = await assistant.ZernioAccounts.AsNoTracking().SingleOrDefaultAsync(cancellationToken)
            ?? throw new ChannelSendException("not_connected", false, "WhatsApp isn't connected.");
        var settings = options.Value;
        content["accountId"] = account.ZernioAccountId;
        content["to"] = to.TrimStart('+');
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{settings.ApiBaseUrl.TrimEnd('/')}/messages")
        {
            Content = new StringContent(JsonSerializer.Serialize(content), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = Bearer(settings);
        // Required by the endpoint; a retried job sends a new message rather than risk dropping it.
        request.Headers.Add("Idempotency-Key", idempotencyKey ?? Guid.NewGuid().ToString());

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(settings.Timeout);
        HttpResponseMessage response;
        try
        {
            response = await httpClients.CreateClient(HttpClientName).SendAsync(request, timeout.Token);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            await RecordAsync("failed:unreachable", cancellationToken);
            throw new ChannelSendException("unavailable", true, "WhatsApp couldn't be reached.");
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                // 429 and 5xx are worth another try; 4xx (bad key, window closed, template missing) are not.
                var transient = (int)response.StatusCode is 429 or >= 500;
                await RecordAsync($"failed:{(int)response.StatusCode}:{ErrorCode(body)}", cancellationToken);
                throw new ChannelSendException(transient ? "unavailable" : "rejected", transient, $"WhatsApp answered {(int)response.StatusCode}.");
            }

            try
            {
                using var json = JsonDocument.Parse(body);
                var root = json.RootElement;
                if (root.TryGetProperty("messageId", out var id) && id.ValueKind == JsonValueKind.String && id.GetString() is { Length: > 0 } messageId)
                {
                    await RecordAsync("sent", cancellationToken);
                    return messageId;
                }

                if (root.TryGetProperty("messageIds", out var ids) && ids.ValueKind == JsonValueKind.Array && ids.GetArrayLength() > 0
                    && ids[0].GetString() is { Length: > 0 } first)
                {
                    await RecordAsync("sent", cancellationToken);
                    return first;
                }
            }
            catch (JsonException)
            {
                // Falls through to the same error as an answer with no id.
            }

            await RecordAsync("failed:no_message_id", cancellationToken);
            throw new ChannelSendException("rejected", false, "WhatsApp gave no message id.");
        }
    }

    /// <summary>Zernio's machine-readable error code (<c>error.code</c>), cut down to safe characters; never its message, which can name the number.</summary>
    private static string ErrorCode(string body)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            if (json.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object
                && error.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String)
            {
                var text = new string((code.GetString() ?? string.Empty).Where(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.').Take(60).ToArray());
                return text.Length > 0 ? text : "unknown";
            }
        }
        catch (JsonException)
        {
            // Not JSON (an HTML error page, say): there is no code to show.
        }

        return "unknown";
    }

    /// <summary>Shown to the platform admin in the agency's panel; the write is independent of the caller's own saves.</summary>
    private async Task RecordAsync(string result, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        await assistant.ZernioAccounts.ExecuteUpdateAsync(u => u.SetProperty(a => a.LastSendAt, now).SetProperty(a => a.LastSendResult, result), cancellationToken);
    }
}

/// <summary>
/// The channel everything above uses: Zernio when the agency has a Zernio account, else the agency's own Meta connection
/// (<see cref="WhatsAppCloudChannel"/>).
/// </summary>
public sealed class ProviderChannel(AssistantDbContext assistant, ZernioChannel zernio, WhatsAppCloudChannel meta) : IMessagingChannel
{
    private async Task<IMessagingChannel> PickAsync(CancellationToken cancellationToken) =>
        await assistant.ZernioAccounts.AsNoTracking().AnyAsync(cancellationToken) ? zernio : meta;

    public async Task<string> SendTextAsync(string to, string text, CancellationToken cancellationToken) =>
        await (await PickAsync(cancellationToken)).SendTextAsync(to, text, cancellationToken);

    public async Task<InboundMedia?> DownloadMediaAsync(string mediaId, int maxBytes, CancellationToken cancellationToken) =>
        await (await PickAsync(cancellationToken)).DownloadMediaAsync(mediaId, maxBytes, cancellationToken);

    public async Task<string> SendCardAsync(string to, string? imageUrl, string body, string buttonLabel, string buttonUrl, CancellationToken cancellationToken) =>
        await (await PickAsync(cancellationToken)).SendCardAsync(to, imageUrl, body, buttonLabel, buttonUrl, cancellationToken);

    public async Task<string> SendCarouselAsync(string to, string body, IReadOnlyList<CarouselCard> cards, string idempotencyKey, CancellationToken cancellationToken) =>
        await (await PickAsync(cancellationToken)).SendCarouselAsync(to, body, cards, idempotencyKey, cancellationToken);

    public async Task<string> SendTemplateAsync(string to, string templateName, string language, IReadOnlyList<string> bodyParams, CancellationToken cancellationToken) =>
        await (await PickAsync(cancellationToken)).SendTemplateAsync(to, templateName, language, bodyParams, cancellationToken);

    public async Task<string> SendImageAsync(string to, string imageUrl, string? caption, CancellationToken cancellationToken) =>
        await (await PickAsync(cancellationToken)).SendImageAsync(to, imageUrl, caption, cancellationToken);
}
