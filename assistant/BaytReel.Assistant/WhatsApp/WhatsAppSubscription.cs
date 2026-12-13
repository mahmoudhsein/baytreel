using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BaytReel.Assistant.WhatsApp;

/// <summary>What Meta said when BaytReel asked about the agency's connection. Never contains the token.</summary>
/// <param name="Subscribed">The business account is subscribed to the app (null when it could not be asked).</param>
/// <param name="SubscribeError">Meta's message when subscribing or asking failed.</param>
/// <param name="NumberOk">Meta knows the phone number ID with this token (null when it could not be asked).</param>
/// <param name="NumberName">The number's display number as Meta shows it.</param>
/// <param name="NumberError">Meta's message when the number could not be read.</param>
public sealed record WhatsAppCheck(bool? Subscribed, string? SubscribeError, bool? NumberOk, string? NumberName, string? NumberError);

/// <summary>
/// Meta only delivers a number's messages to the app's webhook once the business account is subscribed to the app
/// (<c>POST /{waba-id}/subscribed_apps</c>). Saving the callback address in the app is not enough, so BaytReel does it
/// when the agency saves its details and again on "Check connection", which also reports what Meta answered.
/// </summary>
public sealed class WhatsAppSubscription(IHttpClientFactory httpClients, IOptions<WhatsAppOptions> options, ILogger<WhatsAppSubscription> logger)
{
    private sealed record Answer(bool Ok, string? Error, JsonElement? Json);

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

    /// <summary>Subscribes, then reads back the subscription and the number so the agency sees what is wrong.</summary>
    public async Task<WhatsAppCheck> CheckAsync(string? businessAccountId, string phoneNumberId, string accessToken, CancellationToken cancellationToken)
    {
        bool? subscribed = null;
        string? subscribeError = null;
        if (string.IsNullOrEmpty(businessAccountId))
        {
            subscribeError = "No WhatsApp Business Account ID saved.";
        }
        else
        {
            var post = await SendAsync(HttpMethod.Post, $"{Escape(businessAccountId)}/subscribed_apps", accessToken, cancellationToken);
            if (!post.Ok)
            {
                subscribeError = post.Error;
            }

            var get = await SendAsync(HttpMethod.Get, $"{Escape(businessAccountId)}/subscribed_apps", accessToken, cancellationToken);
            if (get.Ok)
            {
                subscribed = get.Json is { } json && json.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array && data.GetArrayLength() > 0;
                if (subscribed == false)
                {
                    subscribeError ??= "Meta lists no app on this business account.";
                }
            }
            else
            {
                subscribeError ??= get.Error;
            }
        }

        var number = await SendAsync(HttpMethod.Get, $"{Escape(phoneNumberId)}?fields=display_phone_number,verified_name", accessToken, cancellationToken);
        string? name = null;
        if (number.Ok && number.Json is { } n && n.TryGetProperty("display_phone_number", out var display))
        {
            name = display.GetString();
        }

        return new WhatsAppCheck(subscribed, subscribeError, number.Ok, name, number.Ok ? null : number.Error);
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
            try
            {
                using var doc = JsonDocument.Parse(body);
                json = doc.RootElement.Clone();
                if (json.Value.TryGetProperty("error", out var error) && error.TryGetProperty("message", out var m))
                {
                    message = m.GetString();
                }
            }
            catch (JsonException)
            {
            }

            return response.IsSuccessStatusCode
                ? new Answer(true, null, json)
                : new Answer(false, Truncate(message ?? $"Meta answered {(int)response.StatusCode}."), json);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return new Answer(false, "Meta could not be reached.", null);
        }
    }

    private static string Truncate(string text) => text.Length <= 300 ? text : text[..300];
}
