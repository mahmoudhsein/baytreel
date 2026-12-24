using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace BaytReel.Studio.Social.Share;

/// <summary>Zernio refused a call or could not be reached. <see cref="Retryable"/> says whether trying again may work.</summary>
public sealed class ZernioApiException(int status, string? code, string message, bool retryable) : Exception(message)
{
    /// <summary>The HTTP status; 0 when Zernio could not be reached.</summary>
    public int Status { get; } = status;

    /// <summary>Zernio's machine-readable error code (for example <c>payment_required</c>), when it gave one.</summary>
    public string? Code { get; } = code;

    public bool Retryable { get; } = retryable;
}

/// <param name="Id">The connection id.</param>
/// <param name="Status"><c>awaiting_authorization</c>, <c>awaiting_selection</c>, <c>connected</c>, <c>failed</c> or <c>expired</c>.</param>
public sealed record ZernioConnection(string Id, string Status, string? AuthUrl, IReadOnlyList<string> AccountIds);

public sealed record ZernioAccountInfo(string Id, string Platform, string ProfileId, string? Username, string? DisplayName, bool NeedsReconnection);

/// <param name="Platforms">Each destination's status (<c>pending</c>, <c>publishing</c>, <c>published</c>, <c>failed</c>) with its link or error.</param>
public sealed record ZernioPost(string Id, string Status, IReadOnlyList<ZernioPostLeg> Platforms);

public sealed record ZernioPostLeg(string Platform, string? AccountId, string Status, string? Url, string? Error);

/// <summary>
/// Zernio's v2 API (<c>https://api.zernio.com/v2</c>) for profiles, connections, media and posts. The key is read only here and is only
/// ever sent to Zernio's own host; the presigned upload address of a file gets no key.
/// </summary>
public sealed class ZernioSocialClient(IHttpClientFactory httpClients, IOptions<SocialShareOptions> options)
{
    public const string HttpClientName = "zernio-social";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Creates the profile that holds one agency's accounts; <paramref name="idempotencyKey"/> makes a retry return the same one.</summary>
    public async Task<string> CreateProfileAsync(string name, string externalId, string idempotencyKey, CancellationToken cancellationToken)
    {
        var body = await SendAsync(HttpMethod.Post, "/profiles", new { name, externalId }, idempotencyKey, cancellationToken);
        return Required(body, "id");
    }

    /// <summary>Starts a Facebook or Instagram login for the profile; the person is sent to <see cref="ZernioConnection.AuthUrl"/>.</summary>
    public async Task<ZernioConnection> StartConnectionAsync(string platform, string profileId, string redirectUrl, CancellationToken cancellationToken)
    {
        // hostedSelection: Zernio shows its own Page / account picker, so the agency's person returns with the connection finished.
        var body = await SendAsync(HttpMethod.Post, "/connections", new { platform, profileId, redirectUrl, hostedSelection = true }, null, cancellationToken);
        return ReadConnection(body);
    }

    public async Task<ZernioConnection> GetConnectionAsync(string connectionId, CancellationToken cancellationToken) =>
        ReadConnection(await SendAsync(HttpMethod.Get, $"/connections/{Uri.EscapeDataString(connectionId)}", null, null, cancellationToken));

    /// <summary>The accounts in a profile (the first 100: an agency connects a handful).</summary>
    public async Task<IReadOnlyList<ZernioAccountInfo>> ListAccountsAsync(string profileId, CancellationToken cancellationToken)
    {
        var body = await SendAsync(HttpMethod.Get, $"/accounts?profileId={Uri.EscapeDataString(profileId)}&limit=100", null, null, cancellationToken);
        if (!body.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return data.EnumerateArray().Select(ReadAccount).ToList();
    }

    public async Task<ZernioAccountInfo> GetAccountAsync(string accountId, CancellationToken cancellationToken)
    {
        return ReadAccount(await SendAsync(HttpMethod.Get, $"/accounts/{Uri.EscapeDataString(accountId)}", null, null, cancellationToken));
    }

    private static ZernioAccountInfo ReadAccount(JsonElement body) => new(
        Required(body, "id"), Required(body, "platform"), Text(body, "profileId") ?? string.Empty, Text(body, "username"), Text(body, "displayName"),
        (body.TryGetProperty("needsReconnection", out var needs) && needs.ValueKind == JsonValueKind.True)
        || (body.TryGetProperty("isActive", out var active) && active.ValueKind == JsonValueKind.False));

    /// <summary>Disconnects an account in Zernio (it stops billing). A missing account counts as done.</summary>
    public async Task DisconnectAccountAsync(string accountId, CancellationToken cancellationToken)
    {
        try
        {
            await SendAsync(HttpMethod.Delete, $"/accounts/{Uri.EscapeDataString(accountId)}", null, null, cancellationToken);
        }
        catch (ZernioApiException e) when (e.Status == (int)HttpStatusCode.NotFound)
        {
            // Already gone in Zernio.
        }
    }

    /// <summary>Uploads one image to Zernio's temporary storage and returns the public address a post can use.</summary>
    public async Task<string> UploadImageAsync(Stream content, long size, string filename, string idempotencyKey, CancellationToken cancellationToken)
    {
        var start = await SendAsync(HttpMethod.Post, "/media/uploads", new { filename, contentType = "image/jpeg", size }, idempotencyKey, cancellationToken);
        var uploadUrl = Required(start, "uploadUrl");
        var publicUrl = Required(start, "url");
        var uploadId = Required(start, "id");
        if (!Uri.TryCreate(uploadUrl, UriKind.Absolute, out var target) || target.Scheme != Uri.UriSchemeHttps)
        {
            throw new ZernioApiException(502, "bad_upload_url", "Zernio gave an upload address that is not https.", true);
        }

        using var timeout = Timeout(cancellationToken);
        try
        {
            using var put = new HttpRequestMessage(HttpMethod.Put, target) { Content = new StreamContent(content) };
            put.Content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
            // The presigned address carries its own signature: the API key is never sent to it.
            using var response = await httpClients.CreateClient(HttpClientName).SendAsync(put, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                throw new ZernioApiException((int)response.StatusCode, "upload_failed", "Zernio's storage refused the image.", (int)response.StatusCode >= 500);
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new ZernioApiException(0, "unreachable", "Zernio's storage could not be reached.", true);
        }

        var done = await SendAsync(HttpMethod.Post, $"/media/uploads/{Uri.EscapeDataString(uploadId)}/complete", new { }, null, cancellationToken);
        return Text(done, "url") ?? publicUrl;
    }

    /// <summary>
    /// Publishes now to one account. The body never carries <c>profileId</c>: Zernio reads it as "file a draft with no platforms" and refuses
    /// the publish; the account id already says which profile the post belongs to. <paramref name="idempotencyKey"/> makes a retry return the first post instead of a second.
    /// </summary>
    public async Task<ZernioPost> CreatePostAsync(
        string profileId, string platform, string accountId, string caption, IReadOnlyList<string> imageUrls, string externalId, string idempotencyKey, CancellationToken cancellationToken)
    {
        var body = await SendAsync(
            HttpMethod.Post,
            "/posts",
            new
            {
                content = caption,
                mediaItems = imageUrls.Select(url => new { type = "image", url }).ToArray(),
                platforms = new[] { new { platform, accountId } },
                publishNow = true,
                externalId,
            },
            idempotencyKey,
            cancellationToken);
        return ReadPost(body);
    }

    public async Task<ZernioPost> GetPostAsync(string postId, CancellationToken cancellationToken) =>
        ReadPost(await SendAsync(HttpMethod.Get, $"/posts/{Uri.EscapeDataString(postId)}", null, null, cancellationToken));

    private static ZernioConnection ReadConnection(JsonElement body) => new(
        Required(body, "id"),
        Required(body, "status"),
        Text(body, "authUrl"),
        body.TryGetProperty("accountIds", out var ids) && ids.ValueKind == JsonValueKind.Array
            ? ids.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.String).Select(i => i.GetString()!).ToList()
            : []);

    private static ZernioPost ReadPost(JsonElement body)
    {
        var legs = new List<ZernioPostLeg>();
        if (body.TryGetProperty("platforms", out var platforms) && platforms.ValueKind == JsonValueKind.Array)
        {
            foreach (var leg in platforms.EnumerateArray())
            {
                legs.Add(new ZernioPostLeg(
                    Text(leg, "platform") ?? string.Empty, Text(leg, "accountId"), Text(leg, "status") ?? "pending",
                    Text(leg, "platformPostUrl") ?? Text(leg, "publishedUrl"), ErrorText(leg)));
            }
        }

        return new ZernioPost(Required(body, "id"), Text(body, "status") ?? "scheduled", legs);
    }

    private static string? ErrorText(JsonElement leg)
    {
        if (!leg.TryGetProperty("error", out var error))
        {
            return null;
        }

        return error.ValueKind switch
        {
            JsonValueKind.String => error.GetString(),
            JsonValueKind.Object => Text(error, "message") ?? Text(error, "code"),
            _ => null,
        };
    }

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string Required(JsonElement element, string name) =>
        Text(element, name) is { Length: > 0 } value ? value : throw new ZernioApiException(502, "bad_answer", $"Zernio's answer had no {name}.", true);

    private CancellationTokenSource Timeout(CancellationToken cancellationToken)
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        source.CancelAfter(options.Value.Timeout);
        return source;
    }

    private async Task<JsonElement> SendAsync(HttpMethod method, string path, object? body, string? idempotencyKey, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        if (!settings.Configured)
        {
            throw new ZernioApiException(0, "not_configured", "Zernio isn't configured on this server.", false);
        }

        using var request = new HttpRequestMessage(method, settings.ApiBaseUrl.TrimEnd('/') + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey);
        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        if (body is not null)
        {
            request.Content = new StringContent(JsonSerializer.Serialize(body, Json), Encoding.UTF8, "application/json");
        }

        using var timeout = Timeout(cancellationToken);
        try
        {
            using var response = await httpClients.CreateClient(HttpClientName).SendAsync(request, timeout.Token);
            var text = await response.Content.ReadAsStringAsync(timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                throw Failure((int)response.StatusCode, text);
            }

            return text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new ZernioApiException(0, "unreachable", "Zernio could not be reached.", true);
        }
        catch (JsonException)
        {
            throw new ZernioApiException(502, "bad_answer", "Zernio's answer could not be read.", true);
        }
    }

    /// <summary>Reads Zernio's typed error (<c>{"error":{"code","message","retryable"}}</c>) or an older plain-text one.</summary>
    private static ZernioApiException Failure(int status, string text)
    {
        string? code = null;
        string message = $"Zernio answered {status}.";
        bool? retryable = null;
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("error", out var error))
            {
                if (error.ValueKind == JsonValueKind.Object)
                {
                    code = Text(error, "code");
                    message = Text(error, "message") ?? message;
                    retryable = error.TryGetProperty("retryable", out var r) && r.ValueKind is JsonValueKind.True or JsonValueKind.False ? r.GetBoolean() : null;
                }
                else if (error.ValueKind == JsonValueKind.String)
                {
                    message = error.GetString() ?? message;
                }
            }
        }
        catch (JsonException)
        {
            // A body that isn't JSON: the status says enough.
        }

        return new ZernioApiException(status, code, message.Length > 300 ? message[..300] : message, retryable ?? (status is 429 or >= 500));
    }
}
