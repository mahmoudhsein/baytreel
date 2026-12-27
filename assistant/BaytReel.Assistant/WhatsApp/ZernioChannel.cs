using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using BaytReel.Assistant.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Logging;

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

    /// <summary>The API for legacy v1 operations: starting a WhatsApp connection and sending media carousels in an inbox conversation.</summary>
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
public sealed class ZernioChannel(AssistantDbContext assistant, IHttpClientFactory httpClients, IOptions<ZernioOptions> options, TimeProvider time, ILogger<ZernioChannel>? logger = null) : IMessagingChannel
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

    public Task<string> SendCarouselInConversationAsync(string to, string body, IReadOnlyList<CarouselCard> cards, string idempotencyKey, string? providerConversationId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(providerConversationId))
        {
            logger?.LogWarning("Zernio carousel has no provider conversation ID; attempting v2 direct delivery");
            return SendCarouselAsync(to, body, cards, idempotencyKey, cancellationToken);
        }

        // The documented Zernio media carousel route is v1/inbox/conversations/{conversationId}/messages.
        // Keep ordinary text, cards and templates on v2; only this native media carousel uses the inbox route.
        return SendAsync(to, new Dictionary<string, object> { ["interactive"] = CarouselPayload.Build(body, cards) },
            cancellationToken, idempotencyKey, providerConversationId);
    }

    public Task<string> SendVisitPickerAsync(string to, string body, string button, IReadOnlyList<CarouselVisitOption> choices, CancellationToken cancellationToken) =>
        SendAsync(to, new Dictionary<string, object> { ["interactive"] = CarouselPayload.BuildVisitPicker(body, button, choices) }, cancellationToken);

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

    /// <summary>Fetch the inbound WhatsApp media through the documented v1 API, using the current agency's
    /// accountId. Never forward the bearer key or accept an account id supplied by an attachment URL.</summary>
    public async Task<InboundMedia?> DownloadMediaAsync(string mediaId, int maxBytes, CancellationToken cancellationToken)
    {
        var account = await assistant.ZernioAccounts.AsNoTracking().SingleOrDefaultAsync(cancellationToken)
            ?? throw new ChannelSendException("not_connected", false, "WhatsApp isn't connected.");
        var settings = options.Value;
        var legacy = new Uri(settings.ConnectBaseUrl.TrimEnd('/') + "/");
        var mediaBase = new Uri(legacy, "whatsapp/media/");
        if (mediaId.StartsWith("/", StringComparison.Ordinal) && !mediaId.StartsWith("//", StringComparison.Ordinal))
            mediaId = new Uri(legacy, mediaId).AbsoluteUri;
        if (Uri.TryCreate(mediaId, UriKind.Absolute, out var absolute))
        {
            if (absolute.Scheme != Uri.UriSchemeHttps || absolute.GetLeftPart(UriPartial.Authority) != mediaBase.GetLeftPart(UriPartial.Authority)
                || !absolute.AbsolutePath.StartsWith(mediaBase.AbsolutePath, StringComparison.Ordinal))
                return null;

            mediaId = Uri.UnescapeDataString(absolute.AbsolutePath[mediaBase.AbsolutePath.Length..]);
        }

        // The documented media id is an opaque identifier, not a relative path or URL.
        if (string.IsNullOrWhiteSpace(mediaId) || mediaId.Length > 200 || !mediaId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            return null;

        var uri = new Uri(mediaBase, $"{Uri.EscapeDataString(mediaId)}?accountId={Uri.EscapeDataString(account.ZernioAccountId)}");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(settings.Timeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Authorization = Bearer(settings);
            using var response = await httpClients.CreateClient(HttpClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                logger?.LogWarning("Zernio media download rejected ({Status})", (int)response.StatusCode);
                return null;
            }
            if (response.Content.Headers.ContentLength > maxBytes) return null;

            // Enforce the limit even if the streaming response does not provide Content-Length.
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var bytes = new MemoryStream();
            var buffer = new byte[8192];
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(), timeout.Token)) > 0)
            {
                if (bytes.Length + read > maxBytes) return null;
                bytes.Write(buffer, 0, read);
            }
            if (bytes.Length == 0) return null;
            var content = bytes.ToArray();
            var contentType = response.Content.Headers.ContentType?.MediaType;
            // WhatsApp voice notes are Ogg/Opus; the binary proxy may use a generic MIME type.
            if (content.AsSpan().StartsWith("OggS"u8)) contentType = "audio/ogg";
            if (contentType is null || !contentType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase)) return null;
            return new InboundMedia(content, contentType);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException && !cancellationToken.IsCancellationRequested)
        {
            logger?.LogWarning("Zernio media download failed ({Reason})", e.GetType().Name);
            return null;
        }
    }

    public async Task SendTypingAsync(string inboundMessageId, string? providerConversationId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(providerConversationId) || providerConversationId is "." or "..") return;
        var account = await assistant.ZernioAccounts.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        var settings = options.Value;
        if (account is null || !settings.Configured) return;

        var conversation = Uri.EscapeDataString(providerConversationId);
        var client = httpClients.CreateClient(HttpClientName);
        // The v2 API derives the account and the latest inbound message from the conversation.
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{settings.ApiBaseUrl.TrimEnd('/')}/conversations/{conversation}/typing-indicators");
        request.Headers.Authorization = Bearer(settings);
        using var response = await client.SendAsync(request, cancellationToken);
        if (response.IsSuccessStatusCode) return;

        // A legacy inbox may not expose the v2 operation yet (as with media carousels).
        // Never retry an ambiguous delivery or rate limit just to display a typing indicator.
        if ((int)response.StatusCode is not (404 or 405))
            throw new ChannelSendException("typing_rejected", false, $"Zernio answered {(int)response.StatusCode}.");

        using var legacy = new HttpRequestMessage(HttpMethod.Post, $"{settings.ConnectBaseUrl.TrimEnd('/')}/inbox/conversations/{conversation}/typing")
        {
            Content = new StringContent(JsonSerializer.Serialize(new { accountId = account.ZernioAccountId }), Encoding.UTF8, "application/json"),
        };
        legacy.Headers.Authorization = Bearer(settings);
        using var fallback = await client.SendAsync(legacy, cancellationToken);
        if (!fallback.IsSuccessStatusCode)
            throw new ChannelSendException("typing_rejected", false, $"Zernio answered {(int)fallback.StatusCode}.");
    }

    private static AuthenticationHeaderValue Bearer(ZernioOptions settings) =>
        string.IsNullOrWhiteSpace(settings.ApiKey)
            ? throw new ChannelSendException("not_connected", false, "Zernio isn't configured on this server.")
            : new AuthenticationHeaderValue("Bearer", settings.ApiKey);

    private async Task<string> SendAsync(string to, Dictionary<string, object> content, CancellationToken cancellationToken, string? idempotencyKey = null, string? conversationId = null)
    {
        var account = await assistant.ZernioAccounts.AsNoTracking().SingleOrDefaultAsync(cancellationToken)
            ?? throw new ChannelSendException("not_connected", false, "WhatsApp isn't connected.");
        var settings = options.Value;
        content["accountId"] = account.ZernioAccountId;
        var inboxCarousel = conversationId is not null;
        if (conversationId is "." or "..") throw new ChannelSendException("carousel_invalid", false, "Invalid provider conversation ID.");
        if (!inboxCarousel) content["to"] = to.TrimStart('+');
        var endpoint = inboxCarousel
            ? $"{settings.ConnectBaseUrl.TrimEnd('/')}/inbox/conversations/{Uri.EscapeDataString(conversationId!)}/messages"
            : $"{settings.ApiBaseUrl.TrimEnd('/')}/messages";
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(JsonSerializer.Serialize(content), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = Bearer(settings);
        // v2 requires this key. Reuse the batch key on carousel sends; v1 does not document idempotent replay.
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
            if (inboxCarousel)
                throw new ChannelSendException("carousel_delivery_unknown", false, "The carousel delivery could not be confirmed.");
            throw new ChannelSendException("unavailable", true, "WhatsApp couldn't be reached.");
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                // 429 and 5xx are worth another try; 4xx (bad key, window closed, template missing) are not.
                var status = (int)response.StatusCode;
                var providerCode = ErrorCode(body);
                var transient = status is 429 or >= 500;
                await RecordAsync($"failed:{status}:{providerCode}", cancellationToken);
                if (idempotencyKey is not null)
                    logger?.LogWarning("Zernio carousel rejected on {Route}: HTTP {Status}, provider code {ProviderCode}",
                        inboxCarousel ? "v1 inbox" : "v2 direct", status, providerCode);
                // v1 does not promise idempotent replay. A timeout/5xx can mean the message was already accepted.
                if (inboxCarousel && (status >= 500 || status == 408))
                    throw new ChannelSendException("carousel_delivery_unknown", false, "The carousel delivery could not be confirmed.");
                throw new ChannelSendException(transient ? "unavailable" : "rejected", transient, $"WhatsApp answered {status}.");
            }

            try
            {
                using var json = JsonDocument.Parse(body);
                var root = json.RootElement;
                // v1 inbox wraps its platform message ID in data; v2 returns it at the root.
                if (inboxCarousel && root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
                    root = data;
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
            if (inboxCarousel)
                throw new ChannelSendException("carousel_delivery_unknown", false, "WhatsApp accepted the request but did not return a message id.");
            throw new ChannelSendException("rejected", false, "WhatsApp gave no message id.");
        }
    }

    /// <summary>Only a machine-readable provider error code, never the message, which can name the number.</summary>
    private static string ErrorCode(string body)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return "unknown";
            foreach (var container in new[] { "platformError", "error", "" })
            {
                var element = root;
                if (container.Length > 0 && (!root.TryGetProperty(container, out element) || element.ValueKind != JsonValueKind.Object))
                    continue;
                if (element.TryGetProperty("code", out var code) && code.ValueKind is JsonValueKind.String or JsonValueKind.Number)
                {
                    var text = new string(code.ToString().Where(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.').Take(60).ToArray());
                    if (text.Length > 0) return text;
                }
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

    public async Task SendTypingAsync(string inboundMessageId, string? providerConversationId, CancellationToken cancellationToken) =>
        await (await PickAsync(cancellationToken)).SendTypingAsync(inboundMessageId, providerConversationId, cancellationToken);

    public async Task<string> SendTextAsync(string to, string text, CancellationToken cancellationToken) =>
        await (await PickAsync(cancellationToken)).SendTextAsync(to, text, cancellationToken);

    public async Task<InboundMedia?> DownloadMediaAsync(string mediaId, int maxBytes, CancellationToken cancellationToken) =>
        await (await PickAsync(cancellationToken)).DownloadMediaAsync(mediaId, maxBytes, cancellationToken);

    public async Task<string> SendCardAsync(string to, string? imageUrl, string body, string buttonLabel, string buttonUrl, CancellationToken cancellationToken) =>
        await (await PickAsync(cancellationToken)).SendCardAsync(to, imageUrl, body, buttonLabel, buttonUrl, cancellationToken);

    public async Task<string> SendCarouselAsync(string to, string body, IReadOnlyList<CarouselCard> cards, string idempotencyKey, CancellationToken cancellationToken) =>
        await (await PickAsync(cancellationToken)).SendCarouselAsync(to, body, cards, idempotencyKey, cancellationToken);

    public async Task<string> SendCarouselInConversationAsync(string to, string body, IReadOnlyList<CarouselCard> cards, string idempotencyKey, string? providerConversationId, CancellationToken cancellationToken) =>
        await (await PickAsync(cancellationToken)).SendCarouselInConversationAsync(to, body, cards, idempotencyKey, providerConversationId, cancellationToken);

    public async Task<string> SendVisitPickerAsync(string to, string body, string button, IReadOnlyList<CarouselVisitOption> choices, CancellationToken cancellationToken) =>
        await (await PickAsync(cancellationToken)).SendVisitPickerAsync(to, body, button, choices, cancellationToken);

    public async Task<string> SendTemplateAsync(string to, string templateName, string language, IReadOnlyList<string> bodyParams, CancellationToken cancellationToken) =>
        await (await PickAsync(cancellationToken)).SendTemplateAsync(to, templateName, language, bodyParams, cancellationToken);

    public async Task<string> SendImageAsync(string to, string imageUrl, string? caption, CancellationToken cancellationToken) =>
        await (await PickAsync(cancellationToken)).SendImageAsync(to, imageUrl, caption, cancellationToken);
}
