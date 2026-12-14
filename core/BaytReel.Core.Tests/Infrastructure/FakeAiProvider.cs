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

    /// <summary>Drops answers queued but never asked for, so one test's leftovers never reach the next call.</summary>
    public void Clear()
    {
        while (_answers.TryDequeue(out _))
        {
        }
    }

    public void Fail(string code = "provider_error", string? detail = null) =>
        _answers.Enqueue(_ => throw new AiUnavailableException(code, "Fake failure.") { Detail = detail });

    public Task<AiProviderResponse> CompleteAsync(AiProviderRequest request, CancellationToken cancellationToken)
    {
        Requests.Enqueue(request);
        if (!_answers.TryDequeue(out var answer))
        {
            throw new InvalidOperationException("FakeAiProvider has no answer queued.");
        }

        return Task.FromResult(answer(request));
    }

    /// <summary>Batches the fake sent, by id: each request answered from the queue right away, in order.</summary>
    public ConcurrentDictionary<string, List<AiProviderBatchResult>> Batches { get; } = new();

    /// <summary>When false, batches stay "in progress" until set back to true.</summary>
    public bool BatchesEnded { get; set; } = true;

    public Task<string> SubmitBatchAsync(IReadOnlyList<AiProviderBatchItem> items, CancellationToken cancellationToken)
    {
        var results = new List<AiProviderBatchResult>();
        foreach (var item in items)
        {
            Requests.Enqueue(item.Request);
            results.Add(_answers.TryDequeue(out var answer)
                ? new AiProviderBatchResult(item.CustomId, answer(item.Request), null)
                : new AiProviderBatchResult(item.CustomId, null, "errored"));
        }

        var id = "batch_" + Guid.NewGuid().ToString("N");
        Batches[id] = results;
        return Task.FromResult(id);
    }

    public Task<bool> IsBatchEndedAsync(string batchId, CancellationToken cancellationToken) => Task.FromResult(BatchesEnded);

    public async IAsyncEnumerable<AiProviderBatchResult> BatchResultsAsync(string batchId, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.Yield();
        foreach (var result in Batches[batchId])
        {
            yield return result;
        }
    }
}
