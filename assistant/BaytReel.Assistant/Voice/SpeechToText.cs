using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BaytReel.Assistant.Voice;

public sealed class SpeechOptions
{
    public const string SectionName = "Assistant:Speech";

    /// <summary>The speech-to-text service's key. Empty switches voice notes off: leads are asked to send text.</summary>
    public string? ApiKey { get; set; }

    public string BaseUrl { get; set; } = "https://api.openai.com/v1";

    /// <summary>A model that follows Lebanese Arabic, English and mixed speech.</summary>
    public string Model { get; set; } = "gpt-4o-transcribe";

    /// <summary>Largest voice note taken, in bytes (about five minutes of a WhatsApp voice note).</summary>
    public int MaxBytes { get; set; } = 1_000_000;

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(40);
}

/// <summary>Speech could not be turned into text (no service set up, too long, refused, unreachable).</summary>
public sealed class SpeechUnavailableException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// Turns a lead's voice note into text. Only the audio goes out: never the lead's name, number or any other detail. The
/// audio is held in memory for the call and never stored.
/// </summary>
public interface ISpeechToText
{
    /// <exception cref="SpeechUnavailableException">The audio could not be transcribed.</exception>
    Task<string> TranscribeAsync(byte[] audio, string contentType, CancellationToken cancellationToken);
}

public sealed class OpenAiSpeechToText(IHttpClientFactory httpClients, IOptions<SpeechOptions> options, ILogger<OpenAiSpeechToText> logger) : ISpeechToText
{
    public const string HttpClientName = "speech-to-text";

    public async Task<string> TranscribeAsync(byte[] audio, string contentType, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        if (string.IsNullOrWhiteSpace(settings.ApiKey))
        {
            throw new SpeechUnavailableException("not_configured", "No speech-to-text service is set up.");
        }

        if (audio.Length == 0 || audio.Length > settings.MaxBytes)
        {
            throw new SpeechUnavailableException("too_long", "The voice note is empty or too long.");
        }

        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(audio);
        file.Headers.ContentType = MediaTypeHeaderValue.Parse(string.IsNullOrWhiteSpace(contentType) ? "audio/ogg" : contentType.Split(';')[0]);
        form.Add(file, "file", "voice.ogg");
        form.Add(new StringContent(settings.Model), "model");
        form.Add(new StringContent("json"), "response_format");
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{settings.BaseUrl.TrimEnd('/')}/audio/transcriptions") { Content = form };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(settings.Timeout);
        try
        {
            using var response = await httpClients.CreateClient(HttpClientName).SendAsync(request, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Speech-to-text refused a voice note with {Status}", (int)response.StatusCode);
                throw new SpeechUnavailableException("rejected", $"The speech service answered {(int)response.StatusCode}.");
            }

            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            return json.RootElement.TryGetProperty("text", out var text) ? text.GetString()?.Trim() ?? string.Empty : string.Empty;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Speech-to-text failed ({Error})", e.GetType().Name);
            throw new SpeechUnavailableException("unavailable", "The speech service could not be reached.");
        }
    }
}
