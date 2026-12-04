using System.Runtime.CompilerServices;

namespace BaytReel.Core.Sources;

/// <summary>
/// One listing page a source found, with what its card on a list page showed (<see cref="WebsiteSourceConfig.CardFields"/>),
/// if anything.
/// </summary>
public sealed record DiscoveredLink(string Id, string Url, Dictionary<string, string>? Card = null);

/// <summary>
/// How far finding the listing pages got, saved while a long sync runs so a sync cut off by a restart goes on from
/// there instead of walking hundreds of list pages again.
/// </summary>
/// <param name="Cap">The listing cap discovery stopped at (a test limit); a checkpoint made for another cap isn't reused.</param>
/// <param name="Complete">Every listing page is found; reading pages can start.</param>
/// <param name="IndexPosition">Which configured index address discovery was on.</param>
/// <param name="Template">That index's address template (it may have gained "{page}" along the way).</param>
/// <param name="NextPage">The list page to read next.</param>
public sealed record DiscoveryCheckpoint(
    List<DiscoveredLink> Links, int Cap, bool Complete, int IndexPosition = 0, string? Template = null, int NextPage = 1);

/// <summary>
/// What an earlier attempt of the same sync run already did (architecture §4.5): listings it read and where
/// discovery got to. A fresh run has neither.
/// </summary>
public sealed class SyncProgress
{
    public static readonly SyncProgress None = new();

    /// <summary>External ids this run already read and stored; they aren't fetched again.</summary>
    public IReadOnlySet<string> AlreadyRead { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    public DiscoveryCheckpoint? Discovery { get; init; }

    /// <summary>Saves a checkpoint for a later attempt of this run.</summary>
    public Func<DiscoveryCheckpoint, CancellationToken, Task> SaveDiscoveryAsync { get; init; } = (_, _) => Task.CompletedTask;

    /// <summary>A source that can't skip work itself still leaves out what this run already stored.</summary>
    internal static async IAsyncEnumerable<SourceRecord> Skip(
        IAsyncEnumerable<SourceRecord> records, IReadOnlySet<string> alreadyRead, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var record in records.WithCancellation(cancellationToken))
        {
            if (record is SourceItemRecord item && alreadyRead.Contains(item.Item.ExternalId))
            {
                continue;
            }

            yield return record;
        }
    }
}
