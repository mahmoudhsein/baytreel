using BaytReel.Core.Data;
using BaytReel.Core.Jobs;
using BaytReel.Core.Listings;
using BaytReel.Core.Sources;
using BaytReel.Fix.Data;
using BaytReel.Fix.Proposals;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BaytReel.Fix.Verification;

public sealed record VerifyFixes(Guid SyncRunId);

/// <summary>Enqueues verification after every sync that read listings; the sync job can run twice, the key keeps it to one.</summary>
public sealed class VerifyAfterSync(IJobQueue jobs) : ISyncFinishedListener
{
    public Task OnSyncFinishedAsync(SyncRun run, CancellationToken cancellationToken) =>
        jobs.EnqueueAsync(new VerifyFixes(run.Id), new EnqueueOptions { IdempotencyKey = $"fix-verify:{run.Id:N}", Priority = JobPriority.Bulk },
            cancellationToken);
}

/// <summary>
/// Checks every exported fix against the listings as the sync just stored them (job <c>fix.verify_fixes</c>,
/// architecture §5, step 6). Only reads listings; writes the result on the proposals. Running it twice gives
/// the same result, so it is idempotent. Nothing is audited: it records what the site shows, not a decision.
/// </summary>
public sealed class VerifyFixesHandler(CoreDbContext core, FixDbContext fix, TimeProvider time, ILogger<VerifyFixesHandler> logger)
    : IJobHandler<VerifyFixes>
{
    public const string JobType = "fix.verify_fixes";

    private const int Chunk = 500;

    public async Task HandleAsync(VerifyFixes payload, JobContext context, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var listingIds = await fix.Proposals.Where(p => p.ExportId != null && p.Status != ProposalStatus.Rejected)
            .Select(p => p.ListingId).Distinct().ToListAsync(cancellationToken);
        var (live, notLive) = (0, 0);
        foreach (var chunk in listingIds.Chunk(Chunk))
        {
            var proposals = await fix.Proposals
                .Where(p => p.ExportId != null && p.Status != ProposalStatus.Rejected && chunk.Contains(p.ListingId))
                .ToListAsync(cancellationToken);
            var listings = await core.Listings.AsNoTracking().Where(l => chunk.Contains(l.Id)).ToDictionaryAsync(l => l.Id, cancellationToken);
            var findingIds = proposals.Select(p => p.FindingId).ToList();
            var parts = (await core.Findings.AsNoTracking().Where(f => findingIds.Contains(f.Id))
                    .Select(f => new { f.Id, f.Params }).ToListAsync(cancellationToken))
                .Where(f => f.Params.GetValueOrDefault("part") == "true").Select(f => f.Id).ToHashSet();
            var gone = (await core.Set<SourceListing>().AsNoTracking().Where(s => chunk.Contains(s.ListingId))
                    .GroupBy(s => s.ListingId)
                    .Select(g => new { ListingId = g.Key, Gone = g.All(s => s.MissingSince != null) })
                    .ToListAsync(cancellationToken))
                .Where(g => g.Gone).Select(g => g.ListingId).ToHashSet();

            foreach (var proposal in proposals)
            {
                var result = FixVerifier.Check(proposal, listings.GetValueOrDefault(proposal.ListingId), parts.Contains(proposal.FindingId),
                    gone.Contains(proposal.ListingId));
                proposal.LiveCheck = result;
                proposal.VerifiedAt = now;
                proposal.AppliedAt = result == LiveCheck.Live ? proposal.AppliedAt ?? now : null;
                live += result == LiveCheck.Live ? 1 : 0;
                notLive += result == LiveCheck.NotLive ? 1 : 0;
            }

            await fix.SaveChangesAsync(cancellationToken);
            fix.ChangeTracker.Clear();
        }

        logger.LogInformation("Verified exported fixes after sync run {RunId}: {Live} live, {NotLive} not live yet", payload.SyncRunId, live, notLive);
    }
}
