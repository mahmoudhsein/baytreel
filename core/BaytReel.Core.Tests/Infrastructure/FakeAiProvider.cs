using System.Collections.Concurrent;
using BaytReel.Core.Ai;

namespace BaytReel.Core.Tests.Infrastructure;

/// <summary>Returns queued canned answers and records the requests it got.</summary>
public sealed class FakeAiProvider : IAiProvider
{
    private readonly ConcurrentQueue<Func<AiProviderRequest, AiProviderResponse>> _answers = new();

    public ConcurrentQueue<AiProviderRequest> Requests { get; } = new();

    public string Name => "fake";

    public void Answer(string json, AiTokenUsage? usage = null, AiStop stop = AiStop.EndTurn, string? model = null) =>
        _answers.Enqueue(r => new AiProviderResponse(stop, json, model ?? r.Model, usage ?? new AiTokenUsage(1000, 200, 0, 0)));

    public void Fail(string code = "provider_error") =>
        _answers.Enqueue(_ => throw new AiUnavailableException(code, "Fake failure."));

    public Task<AiProviderResponse> CompleteAsync(AiProviderRequest request, CancellationToken cancellationToken)
    {
        Requests.Enqueue(request);
        if (!_answers.TryDequeue(out var answer))
        {
            throw new InvalidOperationException("FakeAiProvider has no answer queued.");
        }

        return Task.FromResult(answer(request));
    }
}
