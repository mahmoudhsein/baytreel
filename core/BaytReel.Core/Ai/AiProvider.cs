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
}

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

/// <summary>Claude through the official SDK, with structured output and server-side refusal fallback (as homereel voice fill).</summary>
public sealed class AnthropicAiProvider(IOptions<AnthropicOptions> options) : IAiProvider
{
    private AnthropicClient? _client;

    public string Name => "anthropic";

    public async Task<AiProviderResponse> CompleteAsync(AiProviderRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(options.Value.ApiKey))
        {
            throw new AiUnavailableException("not_configured", "Claude isn't configured (Anthropic:ApiKey).");
        }

        _client ??= new AnthropicClient { ApiKey = options.Value.ApiKey };

        BetaMessage message;
        try
        {
            message = await _client.Beta.Messages.Create(new MessageCreateParams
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
                OutputConfig = new BetaOutputConfig
                {
                    Effort = request.Effort switch
                    {
                        AiEffort.Low => Effort.Low,
                        AiEffort.High => Effort.High,
                        _ => Effort.Medium,
                    },
                    Format = new BetaJsonOutputFormat { Schema = request.OutputSchema },
                },
                Messages = [new BetaUserMessageParam { Content = request.User }],
            }, cancellationToken);
        }
        catch (AnthropicApiException ex)
        {
            throw new AiUnavailableException("provider_error", "Claude request failed.", ex);
        }
        catch (AnthropicIOException ex)
        {
            throw new AiUnavailableException("provider_error", "Claude unreachable.", ex);
        }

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
        return new AiProviderResponse(stop, text, message.Model.Raw() ?? request.Model, usage);
    }
}
