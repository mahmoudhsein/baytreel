using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BaytReel.Assistant.WhatsApp;

public enum CheckStatus
{
    Pass,
    Fail,

    /// <summary>Not asked, because an earlier check already failed.</summary>
    Skipped,
}

/// <summary>One line of the connection test: pass or fail, a machine-readable reason the web app translates, and Meta's own words.</summary>
/// <param name="Reason">Null when it passed. <c>token_expired</c>, <c>token_invalid</c>, <c>meta_unreachable</c>, <c>number_not_found</c>, <c>number_no_access</c>, <c>number_failed</c>, <c>no_business_account</c>, <c>not_subscribed</c>, <c>not_verified</c>, <c>bad_signature</c>, <c>not_receiving</c>.</param>
/// <param name="Detail">What Meta answered (never the token); shown to the admin only.</param>
public sealed record WhatsAppCheckItem(CheckStatus Status, string? Reason = null, string? Detail = null)
{
    public static readonly WhatsAppCheckItem Pass = new(CheckStatus.Pass);

    public static readonly WhatsAppCheckItem Skip = new(CheckStatus.Skipped);

    public static WhatsAppCheckItem Fail(string reason, string? detail = null) => new(CheckStatus.Fail, reason, detail);
}

/// <summary>What BaytReel already knows about the webhook, from Meta's earlier calls.</summary>
public sealed record WebhookState(DateTimeOffset? VerifiedAt, DateTimeOffset? LastCallAt, string? LastCallResult);

/// <summary>The connection test: the access token, the phone number ID and the webhook, each passed or failed on its own. Never contains the token.</summary>
/// <param name="NumberName">The number as Meta shows it, when it passed.</param>
public sealed record WhatsAppCheck(WhatsAppCheckItem Token, WhatsAppCheckItem Number, WhatsAppCheckItem Webhook, string? NumberName);

/// <summary>
/// Meta only delivers a number's messages to the app's webhook once the business account is subscribed to the app
/// (<c>POST /{waba-id}/subscribed_apps</c>). Saving the callback address in the app is not enough, so BaytReel does it
/// when the agency saves its details and again on "Check connection", which also reports what Meta answered.
/// </summary>
public sealed class WhatsAppSubscription(IHttpClientFactory httpClients, IOptions<WhatsAppOptions> options, ILogger<WhatsAppSubscription> logger)
{
    private sealed record Answer(bool Ok, string? Error, JsonElement? Json, int? Code = null, int? Subcode = null, bool Unreachable = false);

    /// <summary>Best effort: a failure is logged and never blocks saving.</summary>
    public async Task<bool> SubscribeAsync(string businessAccountId, string accessToken, CancellationToken cancellationToken)
    {
        var answer = await SendAsync(HttpMethod.Post, $"{Escape(businessAccountId)}/subscribed_apps", accessToken, cancellationToken);
        if (!answer.Ok)
        {
            logger.LogWarning("WhatsApp: subscribing the business account to the app failed ({Error})", answer.Error);
        }

        return answer.Ok;
    }

    /// <summary>
    /// The connection test. One read of the phone number tells the token apart from the number (Meta's error code 190 is the
    /// token); then the business account is subscribed and read back, and the webhook's own history is judged.
    /// </summary>
    public async Task<WhatsAppCheck> CheckAsync(
        string? businessAccountId, string phoneNumberId, string accessToken, WebhookState webhook, CancellationToken cancellationToken)
    {
        var number = await SendAsync(HttpMethod.Get, $"{Escape(phoneNumberId)}?fields=display_phone_number,verified_name", accessToken, cancellationToken);
        if (!number.Ok && number.Unreachable)
        {
            return new WhatsAppCheck(WhatsAppCheckItem.Fail("meta_unreachable"), WhatsAppCheckItem.Skip, WhatsAppCheckItem.Skip, null);
        }

        if (!number.Ok && number.Code == 190)
        {
            var expired = number.Subcode is 463 or 467 || (number.Error?.Contains("expired", StringComparison.OrdinalIgnoreCase) ?? false);
            return new WhatsAppCheck(
                WhatsAppCheckItem.Fail(expired ? "token_expired" : "token_invalid", number.Error), WhatsAppCheckItem.Skip, WhatsAppCheckItem.Skip, null);
        }

        WhatsAppCheckItem numberItem;
        string? name = null;
        if (number.Ok)
        {
            numberItem = WhatsAppCheckItem.Pass;
            if (number.Json is { } n && n.TryGetProperty("display_phone_number", out var display))
            {
                name = display.GetString();
            }
        }
        else
        {
            var reason = number.Code switch
            {
                100 or 33 => "number_not_found",
                10 or 3 or >= 200 and <= 299 => "number_no_access",
                _ => "number_failed",
            };
            numberItem = WhatsAppCheckItem.Fail(reason, number.Error);
        }

        return new WhatsAppCheck(WhatsAppCheckItem.Pass, numberItem, await CheckWebhookAsync(businessAccountId, accessToken, webhook, cancellationToken), name);
    }

    private async Task<WhatsAppCheckItem> CheckWebhookAsync(string? businessAccountId, string accessToken, WebhookState webhook, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(businessAccountId))
        {
            return WhatsAppCheckItem.Fail("no_business_account");
        }

        // Subscribing again is harmless and repairs the common case where the app was never subscribed.
        var post = await SendAsync(HttpMethod.Post, $"{Escape(businessAccountId)}/subscribed_apps", accessToken, cancellationToken);
        var get = await SendAsync(HttpMethod.Get, $"{Escape(businessAccountId)}/subscribed_apps", accessToken, cancellationToken);
        if (!get.Ok)
        {
            return WhatsAppCheckItem.Fail(get.Unreachable ? "meta_unreachable" : "not_subscribed", get.Error ?? post.Error);
        }

        var subscribed = get.Json is { } json && json.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array && data.GetArrayLength() > 0;
        if (!subscribed)
        {
            return WhatsAppCheckItem.Fail("not_subscribed", post.Error);
        }

        if (webhook.VerifiedAt is null)
        {
            return WhatsAppCheckItem.Fail("not_verified");
        }

        if (webhook.LastCallResult == "bad_signature")
        {
            return WhatsAppCheckItem.Fail("bad_signature");
        }

        return webhook.LastCallAt is null ? WhatsAppCheckItem.Fail("not_receiving") : WhatsAppCheckItem.Pass;
    }

    private static string Escape(string id) => id.Contains('?') ? id : Uri.EscapeDataString(id);

    private async Task<Answer> SendAsync(HttpMethod method, string path, string accessToken, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, $"{options.Value.GraphBaseUrl.TrimEnd('/')}/{path}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            using var response = await httpClients.CreateClient(WhatsAppCloudChannel.HttpClientName).SendAsync(request, timeout.Token);
            var body = await response.Content.ReadAsStringAsync(timeout.Token);
            JsonElement? json = null;
            string? message = null;
            int? code = null;
            int? subcode = null;
            try
            {
                using var doc = JsonDocument.Parse(body);
                json = doc.RootElement.Clone();
                if (json.Value.TryGetProperty("error", out var error) && error.TryGetProperty("message", out var m))
                {
                    message = m.GetString();
                }

                if (json.Value.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object)
                {
                    code = e.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.Number && c.TryGetInt32(out var ci) ? ci : null;
                    subcode = e.TryGetProperty("error_subcode", out var sc) && sc.ValueKind == JsonValueKind.Number && sc.TryGetInt32(out var si) ? si : null;
                }
            }
            catch (JsonException)
            {
            }

            return response.IsSuccessStatusCode
                ? new Answer(true, null, json)
                : new Answer(false, Truncate(message ?? $"Meta answered {(int)response.StatusCode}."), json, code, subcode);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return new Answer(false, "Meta could not be reached.", null, Unreachable: true);
        }
    }

    private static string Truncate(string text) => text.Length <= 300 ? text : text[..300];
}
