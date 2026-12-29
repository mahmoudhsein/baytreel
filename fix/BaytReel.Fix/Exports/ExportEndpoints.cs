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

/// <param name="Format">"xlsx" or "csv" (default).</param>
/// <param name="ByAgent">One file per agent, when the agency's REF pattern names agents.</param>
public sealed record CreateExportRequest(string? Language, string? Format = null, bool ByAgent = false);

public sealed record ExportResponse(
    Guid Id,
    FixExportStatus Status,
    string Language,
    int Rows,
    string? RequestedByName,
    DateTimeOffset RequestedAt,
    DateTimeOffset? CompletedAt,
    string Format = ExportFormats.Csv,
    bool ByAgent = false,
    int Live = 0);

/// <summary>Approved fixes not exported yet, and the latest exports.</summary>
/// <param name="AgentsInRefs">The agency's REF pattern names agents, so an export can be split per agent.</param>
public sealed record ExportsOverview(int Waiting, IReadOnlyList<ExportResponse> Items, bool AgentsInRefs = false);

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
/// they apply on their website or CRM; BaytReel never writes there. Everyone in the agency exports
/// and downloads. An exported decision can no longer be undone.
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
        group.MapPost("", Create).RequireAgency(MemberRole.Staff).WithName("FixCreateExport");
        group.MapGet("/{id:guid}/download", Download).WithName("FixDownloadExport");
        return app;
    }

    /// <summary>Approvals and edits, including those left attached to a failed export by an older worker.</summary>
    private static IQueryable<Proposal> Waiting(FixDbContext fix) =>
        fix.Proposals.Where(p => p.Status != ProposalStatus.Rejected
            && (p.ExportId == null || fix.Exports.Any(e => e.Id == p.ExportId && e.Status == FixExportStatus.Failed)));

    private static async Task<Ok<ExportsOverview>> List(CoreDbContext core, FixDbContext fix, CancellationToken cancellationToken)
    {
        var waiting = await Waiting(fix).CountAsync(cancellationToken);
        var exports = await fix.Exports.AsNoTracking().OrderByDescending(e => e.RequestedAt).Take(Latest).ToListAsync(cancellationToken);
        var names = await ProposalEndpoints.NamesAsync(core, exports.Select(e => e.RequestedByUserId), cancellationToken);
        var ids = exports.Select(e => e.Id).ToList();
        var live = await fix.Proposals.AsNoTracking()
            .Where(p => p.ExportId != null && ids.Contains(p.ExportId.Value) && p.LiveCheck == LiveCheck.Live)
            .GroupBy(p => p.ExportId!.Value)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);
        var agents = await AgentRefs.ForAgencyAsync(core, cancellationToken);
        return TypedResults.Ok(new ExportsOverview(waiting, exports.Select(e => Response(e, names, e.Status == FixExportStatus.Ready ? live.GetValueOrDefault(e.Id) : 0)).ToList(),
            agents.NamesAgents));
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

    private static async Task<Results<Ok<ExportResponse>, ValidationProblem, ProblemHttpResult>> Create(
        CreateExportRequest? request,
        CoreDbContext core,
        FixDbContext fix,
        IJobQueue queue,
        ITenantContext tenant,
        AuditLog audit,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var format = request?.Format?.Trim().ToLowerInvariant() ?? ExportFormats.Csv;
        if (!ExportFormats.IsValid(format))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["format"] = [ValidationCodes.Unsupported] });
        }

        if (request?.ByAgent == true && !(await AgentRefs.ForAgencyAsync(core, cancellationToken)).NamesAgents)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["byAgent"] = [ValidationCodes.NotAllowed] });
        }

        var now = time.GetUtcNow();
        var export = new FixExport
        {
            Id = Guid.CreateVersion7(now),
            Status = FixExportStatus.Pending,
            Language = Languages.OrDefault(request?.Language),
            Format = format,
            ByAgent = request?.ByAgent == true,
            RequestedByUserId = tenant.UserId!.Value,
            RequestedAt = now,
        };

        await using var transaction = await core.BeginSharedTransactionAsync(fix, cancellationToken);
        fix.Exports.Add(export);
        await fix.SaveChangesAsync(cancellationToken);
        // Claimed in the same transaction, so two exports at once never carry the same fix.
        export.Rows = await Waiting(fix).ExecuteUpdateAsync(s => s.SetProperty(p => p.ExportId, export.Id)
            .SetProperty(p => p.LiveCheck, (LiveCheck?)null)
            .SetProperty(p => p.AppliedAt, (DateTimeOffset?)null)
            .SetProperty(p => p.VerifiedAt, (DateTimeOffset?)null), cancellationToken);
        if (export.Rows == 0)
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, FixErrorCodes.NothingToExport, "No approved fix is waiting for an export.");
        }

        await fix.SaveChangesAsync(cancellationToken);
        await queue.EnqueueAsync(new BuildFixExport(export.Id),
            new EnqueueOptions { IdempotencyKey = $"fix-export-{export.Id}", Priority = JobPriority.Interactive }, cancellationToken);
        audit.Record(core, "fix.export_requested", "fix_export", export.Id.ToString(), after: new { export.Rows, export.Language, export.Format, export.ByAgent });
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
        var fileName = $"baytreel-fix-{export.RequestedAt.UtcDateTime:yyyy-MM-dd-HHmm}.{FileExtension(export)}";
        return TypedResults.Ok(new DownloadResponse(storage.PresignGet(export.FileKey, fileName), fileName));
    }

    /// <summary>The stored file's extension: a zip of per-agent files, or the format itself.</summary>
    public static string FileExtension(FixExport export) => export.ByAgent ? "zip" : export.Format;

    private static ExportResponse Response(FixExport e, Dictionary<Guid, string?> names, int live = 0) =>
        new(e.Id, e.Status, e.Language, e.Rows, names.GetValueOrDefault(e.RequestedByUserId), e.RequestedAt, e.CompletedAt, e.Format, e.ByAgent, live);
}
