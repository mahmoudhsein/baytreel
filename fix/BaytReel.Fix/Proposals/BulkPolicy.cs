using BaytReel.Core.Checks;

namespace BaytReel.Fix.Proposals;

/// <summary>
/// When "approve all" is offered for one check (architecture §5, step 4). Confirmed rule findings: always.
/// Likely findings with a suggestion: once reviewers have decided a sample of that check one by one and approved
/// nearly all of it as suggested. Verify findings and duplicate groups: never.
/// </summary>
public static class BulkPolicy
{
    /// <summary>One-by-one decisions on a likely check before the rest can be approved at once.</summary>
    public const int SampleSize = 20;

    /// <summary>... of which at least this share approved as suggested (edits and rejections count against).</summary>
    public const double SampleApprovedShare = 0.9;

    /// <summary>
    /// Checks whose finding changes a price, a deal type, an area, a location or a room count: a wrong one misleads a
    /// buyer, so each is looked at one by one, whatever its kind. Never "approve all".
    /// </summary>
    public static readonly IReadOnlySet<string> OneByOneChecks = new HashSet<string>(StringComparer.Ordinal)
    {
        "deal_type_price", "price_per_sqm", "price_outlier", "instalment_price", "price_vs_text", "starting_price",
        "area_vs_text", "counts_vs_text", "location_vs_title", "vague_location", "type_vs_title", "ai_rent_period",
        "fact_conflict", "text_wording", "duplicate_ref",
    };

    public static BulkMode ModeFor(string checkCode, FindingKind kind) => (checkCode, kind) switch
    {
        (NearDuplicateRule.RuleCode, _) => BulkMode.Never,
        _ when OneByOneChecks.Contains(checkCode) => BulkMode.Never,
        (_, FindingKind.Confirmed) => BulkMode.Allowed,
        (_, FindingKind.Likely) => BulkMode.AfterSample,
        _ => BulkMode.Never,
    };

    /// <summary>Whether a sample of <paramref name="decided"/> decisions, <paramref name="approved"/> of them as suggested, unlocks bulk.</summary>
    public static bool SampleUnlocks(int decided, int approved) =>
        decided >= SampleSize && approved >= Math.Ceiling(decided * SampleApprovedShare);
}

public enum BulkMode
{
    Allowed,
    AfterSample,
    Never,
}
