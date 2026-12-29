using BaytReel.Core.Data;
using BaytReel.Core.Jobs;
using BaytReel.Core.Storage;
using BaytReel.Core.Tenancy;
using BaytReel.Fix.Data;
using BaytReel.Fix.Proposals;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Fix.Exports;

public sealed record BuildFixExport(Guid ExportId);

/// <summary>
/// Writes an export's file (job <c>fix.build_export</c>). The proposals it carries were fixed when
/// it was requested, so a second run writes the same file to the same key.
/// </summary>
public sealed class BuildExportHandler(
    CoreDbContext core,
    FixDbContext fix,
    IObjectStorage storage,
    ITenantContext tenant,
    TimeProvider time) : IJobHandler<BuildFixExport>
{
    public const string JobType = "fix.build_export";

    public async Task HandleAsync(BuildFixExport payload, JobContext context, CancellationToken cancellationToken)
    {
        var export = await fix.Exports.SingleOrDefaultAsync(e => e.Id == payload.ExportId, cancellationToken)
            ?? throw new PermanentJobFailureException("The export doesn't exist.");
        if (export.Status != FixExportStatus.Pending)
        {
            return;
        }

        try
        {
            var proposals = await fix.Proposals.AsNoTracking().Where(p => p.ExportId == export.Id).ToListAsync(cancellationToken);
            var listingIds = proposals.Select(p => p.ListingId).Distinct().ToList();
            var findingIds = proposals.Select(p => p.FindingId).ToList();
            var refs = await core.Listings.AsNoTracking().Where(l => listingIds.Contains(l.Id))
                .ToDictionaryAsync(l => l.Id, l => l.Ref, cancellationToken);
            var links = (await core.SourceListings.AsNoTracking()
                    .Where(s => listingIds.Contains(s.ListingId) && s.SourceUrl != null)
                    .OrderBy(s => s.FirstSeenAt)
                    .Select(s => new { s.ListingId, s.SourceUrl })
                    .ToListAsync(cancellationToken))
                .GroupBy(s => s.ListingId).ToDictionary(g => g.Key, g => g.First().SourceUrl);
            var checks = await core.Findings.AsNoTracking().Where(f => findingIds.Contains(f.Id))
                .ToDictionaryAsync(f => f.Id, f => new { f.CheckCode, Part = f.Params.ContainsKey("part") }, cancellationToken);
            var names = await ProposalEndpoints.NamesAsync(core, proposals.Select(p => p.DecidedByUserId), cancellationToken);

            var rows = proposals
                .Select(p => new ExportRow(
                    refs.GetValueOrDefault(p.ListingId), links.GetValueOrDefault(p.ListingId), p.Field, p.OldValue, p.NewValue,
                    checks.GetValueOrDefault(p.FindingId)?.CheckCode ?? "", p.Status, p.Reason, names.GetValueOrDefault(p.DecidedByUserId), p.DecidedAt,
                    checks.GetValueOrDefault(p.FindingId)?.Part ?? false))
                .OrderBy(r => r.Ref, StringComparer.Ordinal).ThenBy(r => r.Field, StringComparer.Ordinal).ThenBy(r => r.CheckCode, StringComparer.Ordinal)
                .ToList();

            var agents = export.ByAgent ? await AgentRefs.ForAgencyAsync(core, cancellationToken) : AgentRefs.None;
            var (bytes, contentType) = ExportFile.Write(rows, export.Language, export.Format, export.ByAgent, agents);
            var key = StorageKeys.For(tenant.AgencyId!.Value, "fix", "exports", $"{export.Id:N}.{ExportEndpoints.FileExtension(export)}");
            await using (var content = new MemoryStream(bytes))
            {
                await storage.PutAsync(key, content, contentType, cancellationToken);
            }

            export.FileKey = key;
            export.Rows = rows.Count;
            export.Status = FixExportStatus.Ready;
            export.CompletedAt = time.GetUtcNow();
            await fix.SaveChangesAsync(cancellationToken);
        }
        catch (Exception error) when (!(error is OperationCanceledException && cancellationToken.IsCancellationRequested)
            && (error is PermanentJobFailureException || context.Attempt >= context.MaxAttempts))
        {
            // A failed file was never handed to the agency. Keep its history, but release the
            // approved decisions together with the status change so they can be exported again.
            await using var transaction = await core.BeginSharedTransactionAsync(fix, CancellationToken.None);
            export.Status = FixExportStatus.Failed;
            export.FileKey = null;
            export.CompletedAt = time.GetUtcNow();
            await fix.SaveChangesAsync(CancellationToken.None);
            await fix.Proposals.Where(p => p.ExportId == export.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.ExportId, (Guid?)null)
                    .SetProperty(p => p.LiveCheck, (LiveCheck?)null)
                    .SetProperty(p => p.AppliedAt, (DateTimeOffset?)null)
                    .SetProperty(p => p.VerifiedAt, (DateTimeOffset?)null), CancellationToken.None);
            await transaction.CommitAsync(CancellationToken.None);
            throw;
        }
    }
}
