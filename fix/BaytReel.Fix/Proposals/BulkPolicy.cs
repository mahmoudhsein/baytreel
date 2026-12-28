using BaytReel.Core.Checks;

namespace BaytReel.Fix.Proposals;

/// <summary>
/// Bulk approval is an explicit opt-in for low-risk, deterministic text corrections only.
/// Confirmed rule suggestions can be approved together; likely rule suggestions require a reviewed sample.
/// AI, factual changes, missing details, photos and checks without a proposed value require individual review.
/// </summary>
public static class BulkPolicy
{
    /// <summary>One-by-one decisions on a likely check before the rest can be approved at once.</summary>
    public const int SampleSize = 20;

    /// <summary>... of which at least this share approved as suggested (edits and rejections count against).</summary>
    public const double SampleApprovedShare = 0.9;

    private static readonly IReadOnlySet<string> BulkSafeChecks = new HashSet<string>(StringComparer.Ordinal)
    {
        "known_typo", "title_format",
    };

    public static BulkMode ModeFor(string checkCode, FindingKind kind) => (checkCode, kind) switch
    {
        _ when !BulkSafeChecks.Contains(checkCode) => BulkMode.Never,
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
