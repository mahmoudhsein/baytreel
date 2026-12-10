using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace BaytReel.Core.Speech;

/// <summary>Turns a voice note into text (architecture §2: Azure AI Speech, as homereel's voice fill).</summary>
public interface ISpeechTranscriber
{
    /// <exception cref="SpeechUnavailableException">No usable transcript.</exception>
    Task<string> TranscribeAsync(Stream audio, string contentType, CancellationToken cancellationToken);
}

/// <param name="Code">"not_configured", "rejected" (the service refused the audio) or "unavailable" (try again later).</param>
/// <param name="Transient">Worth retrying: the service was busy or unreachable.</param>
public sealed class SpeechUnavailableException(string code, bool transient, string message, Exception? inner = null) : Exception(message, inner)
{
    public string Code { get; } = code;

    public bool Transient { get; } = transient;
}

public sealed class SpeechOptions
{
    public const string SectionName = "Speech";

    /// <summary>The Speech resource's address, e.g. <c>https://my-speech.cognitiveservices.azure.com</c>. Unset means voice notes are off.</summary>
    public string? Endpoint { get; set; }

    public string? Key { get; set; }

    /// <summary>Lebanese Arabic and English; naming several lets the service tell which one is spoken.</summary>
    public string[] Locales { get; set; } = ["ar-LB", "en-US"];

    public string ApiVersion { get; set; } = "2025-10-15";

    public TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(2);
}

/// <summary>Azure AI Speech fast transcription (REST, one request per file).</summary>
public sealed class AzureSpeechTranscriber(IOptions<SpeechOptions> options) : ISpeechTranscriber
{
    private static readonly HttpClient Http = new();

    public async Task<string> TranscribeAsync(Stream audio, string contentType, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        if (string.IsNullOrWhiteSpace(settings.Endpoint) || string.IsNullOrWhiteSpace(settings.Key))
        {
            throw new SpeechUnavailableException("not_configured", false, "Speech isn't set up.");
        }

        var url = $"{settings.Endpoint.TrimEnd('/')}/speechtotext/transcriptions:transcribe?api-version={Uri.EscapeDataString(settings.ApiVersion)}";
        using var form = new MultipartFormDataContent();
        var file = new StreamContent(audio);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        form.Add(file, "audio", "voice-note");
        form.Add(new StringContent(JsonSerializer.Serialize(new { locales = settings.Locales }), Encoding.UTF8, "application/json"), "definition");
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = form };
        request.Headers.Add("Ocp-Apim-Subscription-Key", settings.Key);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(settings.Timeout);
        HttpResponseMessage response;
        try
        {
            response = await Http.SendAsync(request, timeout.Token);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new SpeechUnavailableException("unavailable", true, "The speech service didn't answer.", e);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var transient = response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500;
                throw new SpeechUnavailableException(transient ? "unavailable" : "rejected", transient, $"The speech service answered {(int)response.StatusCode}.");
            }

            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            var text = json.RootElement.TryGetProperty("combinedPhrases", out var phrases) && phrases.GetArrayLength() > 0
                ? phrases[0].GetProperty("text").GetString()
                : null;
            return text?.Trim() ?? string.Empty;
        }
    }
}
