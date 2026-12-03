namespace BaytReel.Core.Ai;

public sealed class AiOptions
{
    public const string SectionName = "Ai";

    /// <summary>Model for tasks without their own <see cref="AiTaskSettings.Model"/>.</summary>
    public string DefaultModel { get; set; } = "claude-opus-5-5";

    /// <summary>Per task name: model and effort overrides.</summary>
    public Dictionary<string, AiTaskSettings> Tasks { get; set; } = [];

    /// <summary>USD per million tokens, per model id. A model without a price is refused (fail closed).</summary>
    public Dictionary<string, AiModelPrice> Prices { get; set; } = [];

    /// <summary>Monthly budget of each active product that has no <c>ai_budget_usd</c> limit of its own.</summary>
    public decimal DefaultBudgetUsdPerProduct { get; set; } = 25;

    /// <summary>Share of the budget after which managers are warned.</summary>
    public decimal SoftCapRatio { get; set; } = 0.8m;

    /// <summary>Interactive work keeps running past the budget up to this share of it.</summary>
    public decimal EmergencyRatio { get; set; } = 1.2m;

    /// <summary>What a batch request costs compared with the same request answered at once.</summary>
    public decimal BatchPriceRatio { get; set; } = 0.5m;
}

public sealed class AiTaskSettings
{
    public string? Model { get; set; }

    public AiEffort? Effort { get; set; }
}

public sealed class AiModelPrice
{
    public decimal InputPerMillion { get; set; }

    public decimal OutputPerMillion { get; set; }

    public decimal CacheReadPerMillion { get; set; }

    public decimal CacheWritePerMillion { get; set; }

    public decimal Cost(AiTokenUsage usage) =>
        ((usage.InputTokens * InputPerMillion)
         + (usage.OutputTokens * OutputPerMillion)
         + (usage.CacheReadTokens * CacheReadPerMillion)
         + (usage.CacheWriteTokens * CacheWritePerMillion)) / 1_000_000m;
}
