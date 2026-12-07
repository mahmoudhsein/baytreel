namespace BaytReel.Core.Sources;

/// <summary>
/// Lets a product module act after a sync stored what it read (architecture §5, step 6: Fix verifies its exported
/// fixes). <see cref="SyncRunner"/> calls every registered listener once the run is saved, in the run's tenant.
/// A listener only enqueues a job (with an idempotency key, since the sync job can run twice); it never does the
/// work inline.
/// </summary>
public interface ISyncFinishedListener
{
    Task OnSyncFinishedAsync(SyncRun run, CancellationToken cancellationToken);
}
