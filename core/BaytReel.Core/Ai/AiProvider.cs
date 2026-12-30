using System.Text.Json;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta;
using Anthropic.Models.Beta.Messages;
using Microsoft.Extensions.Options;

namespace BaytReel.Core.Ai;

/// <summary>One model call, already budget-checked; <see cref="AiService"/> is the only caller.</summary>
public interface IAiProvider
{
    string Name { get; }

    /// <exception cref="AiUnavailableException">The provider failed or isn't configured.</exception>
    Task<AiProviderResponse> CompleteAsync(AiProviderRequest request, CancellationToken cancellationToken);

    /// <summary>Sends many requests as one batch (half price, answered within hours); returns the provider's batch id.</summary>
    /// <exception cref="AiUnavailableException">The provider failed or isn't configured.</exception>
    Task<string> SubmitBatchAsync(IReadOnlyList<AiProviderBatchItem> items, CancellationToken cancellationToken);

    /// <summary>Whether every request of the batch has an answer (or failed, or expired).</summary>
    Task<bool> IsBatchEndedAsync(string batchId, CancellationToken cancellationToken);

    /// <summary>The answers of an ended batch, one per request.</summary>
    IAsyncEnumerable<AiProviderBatchResult> BatchResultsAsync(string batchId, CancellationToken cancellationToken);
}

/// <param name="CustomId">Identifies the request in the results (letters, digits, '-' and '_', at most 64).</param>
public sealed record AiProviderBatchItem(string CustomId, AiProviderRequest Request);

/// <summary>A batch request's answer, or why there is none ("errored", "expired", "canceled").</summary>
public sealed record AiProviderBatchResult(string CustomId, AiProviderResponse? Response, string? ErrorCode);

public sealed record AiProviderRequest(
    string Model,
    string System,
    string User,
    int MaxTokens,
    AiEffort Effort,
    IReadOnlyDictionary<string, JsonElement> OutputSchema);

/// <param name="Model">The model that served the call (a fallback may differ from the requested one).</param>
public sealed record AiProviderResponse(AiStop Stop, string Text, string Model, AiTokenUsage Usage);

public enum AiStop
{
    EndTurn,
    MaxTokens,
    Refusal,
    Other,
}

public sealed record AiTokenUsage(long InputTokens, long OutputTokens, long CacheReadTokens, long CacheWriteTokens)
{
    public static readonly AiTokenUsage None = new(0, 0, 0, 0);
}

public sealed class AnthropicOptions
{
    public const string SectionName = "Anthropic";

    /// <summary>From user secrets locally and app settings (<c>Anthropic__ApiKey</c>) in production; never committed.</summary>
    public string? ApiKey { get; set; }
}

internal static class AiProviderErrors
{
    public const string Billing = "provider_billing";
    public const string Authentication = "provider_authentication";

    // Anthropic reports exhausted prepaid credit as an invalid_request_error (HTTP 400).
    // Do not treat every 400, 429, or agency budget refusal as a billing problem.
    public static string Classify(string? message, int? statusCode = null) =>
        statusCode == 401 ? Authentication :
        message is not null && (message.Contains("credit balance is too low", StringComparison.OrdinalIgnoreCase)
            || message.Contains("insufficient credit balance", StringComparison.OrdinalIgnoreCase)
            || message.Contains("insufficient credits", StringComparison.OrdinalIgnoreCase)
            || message.Contains("payment required", StringComparison.OrdinalIgnoreCase))
            ? Billing
            : "provider_error";

    public static string ClassifyBatchError<T>(T error)
    {
        try
        {
            var json = JsonSerializer.Serialize(error);
            // Batch item errors can carry the same typed error without an HTTP status.
            var code = Classify(json, json.Contains("\"type\":\"authentication_error\"", StringComparison.Ordinal) ? 401 : null);
            return code is Billing or Authentication ? code : "errored";
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            // A provider's unrecognized error payload must not interrupt the rest of a batch.
            return "errored";
        }
    }
}

/// <summary>Claude through the official SDK, with structured output and server-side refusal fallback (as homereel voice fill).</summary>
public sealed class AnthropicAiProvider(IOptions<AnthropicOptions> options) : IAiProvider
{
    private AnthropicClient? _client;

    public string Name => "anthropic";

    public async Task<AiProviderResponse> CompleteAsync(AiProviderRequest request, CancellationToken cancellationToken)
    {
        BetaMessage message;
        try
        {
            message = await Client.Beta.Messages.Create(new MessageCreateParams
            {
                Model = request.Model,
                MaxTokens = request.MaxTokens,
                // A refused request is re-served by a fallback model inside the same call.
                Betas = [AnthropicBeta.ServerSideFallback2026_07_01],
                Fallbacks = new Default(),
                // Task instructions are stable per prompt version: cache them.
                System = new List<BetaTextBlockParam>
                {
                    new() { Text = request.System, CacheControl = new BetaCacheControlEphemeral() },
                },
                OutputConfig = OutputConfig(request),
                Messages = [new BetaUserMessageParam { Content = request.User }],
            }, cancellationToken);
        }
        catch (AnthropicApiException ex)
        {
            throw new AiUnavailableException(AiProviderErrors.Classify(ex.Message, (int)ex.StatusCode), "Claude request failed.", ex) { Detail = ex.GetType().Name + ": " + ex.Message };
        }
        catch (AnthropicIOException ex)
        {
            throw new AiUnavailableException("provider_error", "Claude unreachable.", ex) { Detail = ex.GetType().Name + ": " + ex.Message };
        }

        return Response(message, request.Model);
    }

    public async Task<string> SubmitBatchAsync(IReadOnlyList<AiProviderBatchItem> items, CancellationToken cancellationToken)
    {
        try
        {
            var batch = await Client.Beta.Messages.Batches.Create(new Anthropic.Models.Beta.Messages.Batches.BatchCreateParams
            {
                Requests = items.Select(item => new Anthropic.Models.Beta.Messages.Batches.Request
                {
                    CustomID = item.CustomId,
                    Params = new Anthropic.Models.Beta.Messages.Batches.Params
                    {
                        Model = item.Request.Model,
                        MaxTokens = item.Request.MaxTokens,
                        System = new List<BetaTextBlockParam>
                        {
                            new() { Text = item.Request.System, CacheControl = new BetaCacheControlEphemeral() },
                        },
                        OutputConfig = OutputConfig(item.Request),
                        Messages = [new BetaUserMessageParam { Content = item.Request.User }],
                    },
                }).ToList(),
            }, cancellationToken);
            return batch.ID;
        }
        catch (AnthropicApiException ex)
        {
            throw new AiUnavailableException(AiProviderErrors.Classify(ex.Message, (int)ex.StatusCode), "Claude batch request failed.", ex);
        }
        catch (AnthropicIOException ex)
        {
            throw new AiUnavailableException("provider_error", "Claude unreachable.", ex);
        }
    }

    public async Task<bool> IsBatchEndedAsync(string batchId, CancellationToken cancellationToken)
    {
        try
        {
            var batch = await Client.Beta.Messages.Batches.Retrieve(batchId, new Anthropic.Models.Beta.Messages.Batches.BatchRetrieveParams(), cancellationToken);
            return batch.ProcessingStatus.Value() == Anthropic.Models.Beta.Messages.Batches.ProcessingStatus.Ended;
        }
        catch (Exception ex) when (ex is AnthropicApiException or AnthropicIOException)
        {
            throw new AiUnavailableException("provider_error", "Claude batch status couldn't be read.", ex);
        }
    }

    public async IAsyncEnumerable<AiProviderBatchResult> BatchResultsAsync(string batchId, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var item in Client.Beta.Messages.Batches.ResultsStreaming(batchId, new Anthropic.Models.Beta.Messages.Batches.BatchResultsParams(), cancellationToken))
        {
            yield return item.Result.TryPickSucceeded(out var succeeded)
                ? new AiProviderBatchResult(item.CustomID, Response(succeeded.Message, succeeded.Message.Model.Raw() ?? ""), null)
                : new AiProviderBatchResult(item.CustomID, null, item.Result.TryPickErrored(out var errored) ? AiProviderErrors.ClassifyBatchError(errored) : item.Result.TryPickExpired(out _) ? "expired" : "canceled");
        }
    }

    private AnthropicClient Client => string.IsNullOrWhiteSpace(options.Value.ApiKey)
        ? throw new AiUnavailableException("not_configured", "Claude isn't configured (Anthropic:ApiKey).")
        : _client ??= new AnthropicClient { ApiKey = options.Value.ApiKey };

    private static BetaOutputConfig OutputConfig(AiProviderRequest request) => new()
    {
        Effort = request.Effort switch
        {
            AiEffort.Low => Effort.Low,
            AiEffort.High => Effort.High,
            _ => Effort.Medium,
        },
        Format = new BetaJsonOutputFormat { Schema = request.OutputSchema },
    };

    private static AiProviderResponse Response(BetaMessage message, string requestedModel)
    {
        var stop = message.StopReason?.Value() switch
        {
            BetaStopReason.EndTurn => AiStop.EndTurn,
            BetaStopReason.MaxTokens => AiStop.MaxTokens,
            BetaStopReason.Refusal => AiStop.Refusal,
            _ => AiStop.Other,
        };
        var text = string.Concat(message.Content.Select(b => b.Value).OfType<BetaTextBlock>().Select(t => t.Text));
        var usage = new AiTokenUsage(
            message.Usage.InputTokens,
            message.Usage.OutputTokens,
            message.Usage.CacheReadInputTokens ?? 0,
            message.Usage.CacheCreationInputTokens ?? 0);
        return new AiProviderResponse(stop, text, message.Model.Raw() ?? requestedModel, usage);
    }
}
