using BaytReel.Core.Audit;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Jobs;
using BaytReel.Core.Products;
using BaytReel.Core.Storage;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Web;
using BaytReel.Fix.Data;
using BaytReel.Fix.Proposals;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Fix.Exports;

public sealed record CreateExportRequest(string? Language);

public sealed record ExportResponse(
    Guid Id,
    FixExportStatus Status,
    string Language,
    int Rows,
    string? RequestedByName,
    DateTimeOffset RequestedAt,
    DateTimeOffset? CompletedAt);

/// <summary>Approved fixes not exported yet, and the latest exports.</summary>
public sealed record ExportsOverview(int Waiting, IReadOnlyList<ExportResponse> Items);

public sealed record DownloadResponse(string Url, string FileName);

/// <summary>One approved fix the next export will carry, as the reviewer decided it.</summary>
public sealed record PendingFix(
    Guid FindingId,
    Guid ListingId,
    string? Ref,
    string? Title,
    string? Field,
    string? OldValue,
    string? NewValue,
    string CheckCode,
    ProposalStatus Status,
    string? Reason);

/// <summary>The first <see cref="ExportEndpoints.PendingShown"/> fixes waiting for an export, and how many there are.</summary>
public sealed record PendingFixes(int Total, IReadOnlyList<PendingFix> Items);

/// <summary>
/// The Fix export (architecture §5, step 5): approved and edited fixes go to the agency as a file
/// they apply on their website or CRM; BaytReel never writes there. Owners and managers export;
/// everyone in the agency can download. An exported decision can no longer be undone.
/// </summary>
public static class ExportEndpoints
{
    public const int Latest = 20;
    public const int PendingShown = 100;

    public static IEndpointRouteBuilder MapExportEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/fix/exports").WithTags("Fix").RequireAgency().RequireProduct(Product.Fix);
        group.MapGet("", List).WithName("FixExports");
        group.MapGet("/pending", Pending).WithName("FixPendingExport");
        group.MapPost("", Create).RequireAgency(MemberRole.Manager).WithName("FixCreateExport");
        group.MapGet("/{id:guid}/download", Download).WithName("FixDownloadExport");
        return app;
    }

    /// <summary>What the next export would carry: approvals and edits, not rejections.</summary>
    private static IQueryable<Proposal> Waiting(FixDbContext fix) =>
        fix.Proposals.Where(p => p.ExportId == null && p.Status != ProposalStatus.Rejected);

    private static async Task<Ok<ExportsOverview>> List(CoreDbContext core, FixDbContext fix, CancellationToken cancellationToken)
    {
        var waiting = await Waiting(fix).CountAsync(cancellationToken);
        var exports = await fix.Exports.AsNoTracking().OrderByDescending(e => e.RequestedAt).Take(Latest).ToListAsync(cancellationToken);
        var names = await ProposalEndpoints.NamesAsync(core, exports.Select(e => e.RequestedByUserId), cancellationToken);
        return TypedResults.Ok(new ExportsOverview(waiting, exports.Select(e => Response(e, names)).ToList()));
    }

    /// <summary>What "Export" would hand the agency right now, so nobody exports blind (decisions are final once exported).</summary>
    private static async Task<Ok<PendingFixes>> Pending(CoreDbContext core, FixDbContext fix, CancellationToken cancellationToken)
    {
        var waiting = Waiting(fix).AsNoTracking();
        var total = await waiting.CountAsync(cancellationToken);
        var proposals = await waiting.OrderBy(p => p.DecidedAt).Take(PendingShown).ToListAsync(cancellationToken);
        var listingIds = proposals.Select(p => p.ListingId).Distinct().ToList();
        var findingIds = proposals.Select(p => p.FindingId).ToList();
        var listings = await core.Listings.AsNoTracking().Where(l => listingIds.Contains(l.Id))
            .Select(l => new { l.Id, l.Ref, l.Title })
            .ToDictionaryAsync(l => l.Id, cancellationToken);
        var checks = await core.Findings.AsNoTracking().Where(f => findingIds.Contains(f.Id))
            .ToDictionaryAsync(f => f.Id, f => f.CheckCode, cancellationToken);
        var items = proposals
            .Select(p => new PendingFix(
                p.FindingId, p.ListingId, listings.GetValueOrDefault(p.ListingId)?.Ref, listings.GetValueOrDefault(p.ListingId)?.Title,
                p.Field, p.OldValue, p.NewValue, checks.GetValueOrDefault(p.FindingId) ?? "", p.Status, p.Reason))
            .OrderBy(i => i.Ref, StringComparer.Ordinal).ThenBy(i => i.Field, StringComparer.Ordinal)
            .ToList();
        return TypedResults.Ok(new PendingFixes(total, items));
    }

    private static async Task<Results<Ok<ExportResponse>, ProblemHttpResult>> Create(
        CreateExportRequest? request,
        CoreDbContext core,
        FixDbContext fix,
        IJobQueue queue,
        ITenantContext tenant,
        AuditLog audit,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var export = new FixExport
        {
            Id = Guid.CreateVersion7(now),
            Status = FixExportStatus.Pending,
            Language = Languages.OrDefault(request?.Language),
            RequestedByUserId = tenant.UserId!.Value,
            RequestedAt = now,
        };

        await using var transaction = await core.BeginSharedTransactionAsync(fix, cancellationToken);
        fix.Exports.Add(export);
        await fix.SaveChangesAsync(cancellationToken);
        // Claimed in the same transaction, so two exports at once never carry the same fix.
        export.Rows = await Waiting(fix).ExecuteUpdateAsync(s => s.SetProperty(p => p.ExportId, export.Id), cancellationToken);
        if (export.Rows == 0)
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, FixErrorCodes.NothingToExport, "No approved fix is waiting for an export.");
        }

        await fix.SaveChangesAsync(cancellationToken);
        await queue.EnqueueAsync(new BuildFixExport(export.Id),
            new EnqueueOptions { IdempotencyKey = $"fix-export-{export.Id}", Priority = JobPriority.Interactive }, cancellationToken);
        audit.Record(core, "fix.export_requested", "fix_export", export.Id.ToString(), after: new { export.Rows, export.Language });
        await core.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        var names = await ProposalEndpoints.NamesAsync(core, [export.RequestedByUserId], cancellationToken);
        return TypedResults.Ok(Response(export, names));
    }

    private static async Task<Results<Ok<DownloadResponse>, ProblemHttpResult>> Download(
        Guid id, CoreDbContext core, FixDbContext fix, IObjectStorage storage, AuditLog audit, CancellationToken cancellationToken)
    {
        var export = await fix.Exports.AsNoTracking().SingleOrDefaultAsync(e => e.Id == id, cancellationToken);
        if (export is not { Status: FixExportStatus.Ready, FileKey: not null })
        {
            return Problems.NotFound();
        }

        audit.Record(core, "fix.export_downloaded", "fix_export", export.Id.ToString());
        await core.SaveChangesAsync(cancellationToken);
        var fileName = $"baytreel-fix-{export.RequestedAt.UtcDateTime:yyyy-MM-dd-HHmm}.csv";
        return TypedResults.Ok(new DownloadResponse(storage.PresignGet(export.FileKey, fileName), fileName));
    }

    private static ExportResponse Response(FixExport e, Dictionary<Guid, string?> names) =>
        new(e.Id, e.Status, e.Language, e.Rows, names.GetValueOrDefault(e.RequestedByUserId), e.RequestedAt, e.CompletedAt);
}
