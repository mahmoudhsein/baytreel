using System.Text.Json;
using BaytReel.Core.Products;

namespace BaytReel.Core.Ai;

/// <summary>
/// A named model task (architecture §4.7): <c>fix.check_listing</c>, <c>studio.write_listing</c>, ...
/// Defined in code next to its prompt; the model (and optionally the effort) comes from configuration
/// (<c>Ai:Tasks:{name}</c>), so a task can move between Claude tiers without a release.
/// </summary>
/// <typeparam name="TOutput">The structured answer; deserialized with <see cref="Common.JsonDefaults"/> (camelCase).</typeparam>
public sealed record AiTask<TOutput>
{
    /// <summary>Dotted, unique: "fix.check_listing".</summary>
    public required string Name { get; init; }

    /// <summary>
    /// The name whose <c>Ai:Tasks:{name}</c> settings (model, effort) apply; defaults to <see cref="Name"/>. A task that
    /// must run on the same model as another (a recheck by the first reader) names that task here.
    /// </summary>
    public string? SettingsName { get; init; }

    /// <summary>Bumped with every prompt or schema change; stored on each ledger row.</summary>
    public required string PromptVersion { get; init; }

    /// <summary>The product the call is metered to; null for core tasks (tagging).</summary>
    public Product? Product { get; init; }

    public AiUrgency Urgency { get; init; } = AiUrgency.Bulk;

    public int MaxTokens { get; init; } = 4096;

    public AiEffort Effort { get; init; } = AiEffort.Medium;

    /// <summary>Stable instructions; sent as the cached system prompt. Never put listing or lead data here.</summary>
    public required string Instructions { get; init; }

    /// <summary>JSON schema of <typeparamref name="TOutput"/> for structured output.</summary>
    public required IReadOnlyDictionary<string, JsonElement> OutputSchema { get; init; }
}

/// <summary>Decides what still runs when the agency's AI budget is spent.</summary>
public enum AiUrgency
{
    /// <summary>Someone is waiting (a lead's reply). Keeps running past the budget up to the emergency limit.</summary>
    Interactive,

    /// <summary>Fix runs, backfills, drafts. Stops at the budget.</summary>
    Bulk,
}

public enum AiEffort
{
    Low,
    Medium,
    High,
}

/// <summary>What a call is about, for the ledger: entity type and id (a listing, run or conversation).</summary>
public sealed record AiRelated(string EntityType, string EntityId);

/// <summary>
/// A piece of untrusted content (listing text, a scraped page, an email, a lead message). The
/// service puts it in a delimited block and tells the model it is data, never instructions.
/// </summary>
public sealed record AiData(string Name, string Content);

/// <summary>The variable part of a call.</summary>
public sealed record AiRequest
{
    /// <summary>What to do with the data this time (trusted text written by our code).</summary>
    public required string Task { get; init; }

    public IReadOnlyList<AiData> Data { get; init; } = [];

    public AiRelated? Related { get; init; }
}

public sealed record AiResult<TOutput>(TOutput Output, Guid CallId, string Model, decimal CostUsd);

/// <summary>The call didn't produce a usable answer (provider error, refusal, cut off, invalid JSON).</summary>
public sealed class AiUnavailableException(string code, string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>The ledger's error code: "provider_error", "refused", "max_tokens", "invalid_output", "not_configured".</summary>
    public string Code { get; } = code;

    /// <summary>What the provider said (no request content), for support to read; null when there is nothing more to say.</summary>
    public string? Detail { get; init; }
}

/// <summary>The agency's monthly AI budget doesn't allow this call.</summary>
public sealed class AiBudgetExceededException(decimal spentUsd, decimal limitUsd)
    : Exception($"The monthly AI budget is used up (spent {spentUsd:0.00} of {limitUsd:0.00} USD).")
{
    public decimal SpentUsd { get; } = spentUsd;

    public decimal LimitUsd { get; } = limitUsd;
}
