using BaytReel.Core.Audit;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Features.Sources;
using BaytReel.Core.Jobs;
using BaytReel.Core.Sources;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BaytReel.Core.Features.Admin;

public sealed record AdminSourceResponse(Guid AgencyId, string AgencyName, SourceHealthResponse Source);

/// <summary>Platform admin: every agency's sources with their health, and "sync now" for the first sync.</summary>
public static class AdminSourceEndpoints
{
    public static IEndpointRouteBuilder MapAdminSourceEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/admin/sources").WithTags("Admin").RequirePlatformAdmin();
        group.MapGet("", List).WithName("AdminListSources");
        group.MapPost("/{id:guid}/sync", SyncNow).WithName("AdminSyncSource");
        return app;
    }

    private static async Task<Ok<List<AdminSourceResponse>>> List(
        IPlatformDb platformDb, TimeProvider time, IOptions<SyncOptions> options, CancellationToken cancellationToken)
    {
        await using var db = platformDb.Create();
        var now = time.GetUtcNow();
        var sources = await (from s in db.ListingSources.AsNoTracking()
                             join a in db.Agencies.AsNoTracking() on s.AgencyId equals a.Id
                             orderby a.Name, s.Name
                             select new { Source = s, AgencyName = a.Name }).ToListAsync(cancellationToken);
        var result = new List<AdminSourceResponse>();
        foreach (var row in sources)
        {
            result.Add(new AdminSourceResponse(row.Source.AgencyId, row.AgencyName,
                await SourceEndpoints.HealthAsync(db, row.Source, now, options.Value, cancellationToken)));
        }

        return TypedResults.Ok(result);
    }

    private static async Task<Results<Accepted, ProblemHttpResult>> SyncNow(
        Guid id, IPlatformDb platformDb, IPlatformJobQueue queue, AuditLog audit, CancellationToken cancellationToken)
    {
        await using var db = platformDb.Create();
        var source = await db.ListingSources.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, cancellationToken);
        if (source is null)
        {
            return Problems.NotFound();
        }

        if (await SourceEndpoints.PendingSyncsAsync(db, id, cancellationToken) > 0)
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, SourceErrorCodes.SyncAlreadyQueued, "A sync of this source is already queued or running.");
        }

        await queue.EnqueueAsync(source.AgencyId, new SyncSource(id), new EnqueueOptions { Priority = JobPriority.Normal }, cancellationToken);
        audit.Record(db, "admin.source_sync_requested", "listing_source", id.ToString(), agencyId: source.AgencyId, byPlatformAdmin: true);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Accepted((string?)null);
    }
}
