using BaytReel.Core.Speech;

namespace BaytReel.Core.Tests.Infrastructure;

/// <summary>Answers transcriptions without Azure: set <see cref="Transcript"/>, or <see cref="Failure"/> to make it fail.</summary>
public sealed class FakeSpeechTranscriber : ISpeechTranscriber
{
    public string Transcript { get; set; } = "";

    public SpeechUnavailableException? Failure { get; set; }

    public Task<string> TranscribeAsync(Stream audio, string contentType, CancellationToken cancellationToken) =>
        Failure is null ? Task.FromResult(Transcript) : throw Failure;
}
