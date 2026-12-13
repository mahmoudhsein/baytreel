using System.Net.Http.Headers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BaytReel.Assistant.WhatsApp;

/// <summary>
/// Meta only delivers a number's messages to the app's webhook once the business account is subscribed to the app
/// (<c>POST /{waba-id}/subscribed_apps</c>). Saving the callback address in the app is not enough, so BaytReel does it
/// when the agency saves its details. Best effort: a failure is logged and never blocks saving.
/// </summary>
public sealed class WhatsAppSubscription(IHttpClientFactory httpClients, IOptions<WhatsAppOptions> options, ILogger<WhatsAppSubscription> logger)
{
    public async Task<bool> SubscribeAsync(string businessAccountId, string accessToken, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{settings.GraphBaseUrl.TrimEnd('/')}/{Uri.EscapeDataString(businessAccountId)}/subscribed_apps");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            using var response = await httpClients.CreateClient(WhatsAppCloudChannel.HttpClientName).SendAsync(request, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("WhatsApp: subscribing the business account to the app was refused with {Status}", (int)response.StatusCode);
            }

            return response.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("WhatsApp: subscribing the business account to the app failed ({Error})", e.GetType().Name);
            return false;
        }
    }
}
