using BaytReel.Core.Audit;
using BaytReel.Core.Checks;
using BaytReel.Core.Data;
using BaytReel.Core.Jobs;
using BaytReel.Core.Products;
using BaytReel.Core.Sources;
using BaytReel.Core.Tenancy;
using BaytReel.Fix.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BaytReel.Fix.AiReview;

/// <summary>
/// Starts an AI review run (architecture §4.8): the Run button's request, and the run that follows every sync.
/// One run at a time; a listing already reviewed unchanged is left out when the run picks its listings, so a run costs
/// only what changed.
/// </summary>
public sealed class AiReviewStarter(CoreDbContext core, FixDbContext fix, IJobQueue queue, AuditLog audit, TimeProvider time)
{
    /// <summary>How long a run after a sync waits, so the sync's rule checks come first and the AI is told what they raised.</summary>
    internal static readonly TimeSpan AfterSyncDelay = TimeSpan.FromMinutes(2);

    /// <param name="userId">The person who pressed the button; null for the run after a sync (no one asked for it).</param>
    /// <returns>The new run, or null when one is already running.</returns>
    public async Task<AiReviewRun?> StartAsync(Guid? userId, int? limit, CancellationToken cancellationToken)
    {
        if (await fix.AiReviewRuns.AnyAsync(r => r.Status == AiReviewStatus.Queued || r.Status == AiReviewStatus.Submitted, cancellationToken))
        {
            return null;
        }

        var now = time.GetUtcNow();
        var run = new AiReviewRun
        {
            Id = Guid.CreateVersion7(now),
            Status = AiReviewStatus.Queued,
            Limit = limit,
            RequestedByUserId = userId ?? Guid.Empty,
            RequestedAt = now,
        };

        await using var transaction = await core.BeginSharedTransactionAsync(fix, cancellationToken);
        fix.AiReviewRuns.Add(run);
        await fix.SaveChangesAsync(cancellationToken);
        if (userId is not null)
        {
            // The button: the rule checks and the AI review start together. After a sync the sync has already queued the checks.
            await queue.EnqueueAsync(new CheckListings(), new EnqueueOptions { IdempotencyKey = $"fix-run-checks-{run.Id:N}" }, cancellationToken);
        }

        await queue.EnqueueAsync(new SubmitAiReview(run.Id),
            new EnqueueOptions { IdempotencyKey = $"fix-ai-review-{run.Id:N}", RunAfter = userId is null ? now + AfterSyncDelay : null }, cancellationToken);
        if (userId is not null)
        {
            audit.Record(core, "fix.ai_review_started", "fix_ai_review_run", run.Id.ToString(), after: new { run.Limit });
        }

        await core.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return run;
    }
}

/// <summary>
/// After every sync that read listings, an agency with BaytReel Fix gets an AI review of the listings that changed, behind
/// the rule checks the sync already queued. Nobody presses a button; how it went shows on the Listings page.
/// </summary>
public sealed class AiReviewAfterSync(CoreDbContext core, AiReviewStarter starter, TimeProvider time, ILogger<AiReviewAfterSync> logger)
    : ISyncFinishedListener
{
    public async Task OnSyncFinishedAsync(SyncRun run, CancellationToken cancellationToken)
    {
        var fixProduct = await core.AgencyProducts.AsNoTracking().SingleOrDefaultAsync(p => p.Product == Product.Fix, cancellationToken);
        if (fixProduct is null || !fixProduct.IsActiveAt(time.GetUtcNow()))
        {
            return;
        }

        try
        {
            await starter.StartAsync(null, null, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The sync itself succeeded and must not be redone because the review couldn't be queued.
            logger.LogWarning(ex, "The AI review after sync {RunId} could not be started", run.Id);
        }
    }
}
