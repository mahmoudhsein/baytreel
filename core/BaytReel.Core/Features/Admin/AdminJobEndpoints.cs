using BaytReel.Core.Ai;
using BaytReel.Core.Audit;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Jobs;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Core.Features.Admin;

public sealed record AdminJobResponse(
    Guid Id,
    Guid? AgencyId,
    string Type,
    JobStatus Status,
    int Attempts,
    int MaxAttempts,
    string? LastError,
    DateTimeOffset CreatedAt,
    DateTimeOffset RunAfter,
    DateTimeOffset? FinishedAt);

public sealed record AdminAiUsageResponse(Guid AgencyId, string AgencyName, int Calls, int Failed, int Refused, decimal CostUsd);

/// <summary>Platform admin: failed and dead jobs (retry them) and this month's AI spend per agency.</summary>
public static class AdminJobEndpoints
{
    public static IEndpointRouteBuilder MapAdminJobEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/admin").WithTags("Admin").RequirePlatformAdmin();
        group.MapGet("/jobs", ListJobs).WithName("AdminListJobs");
        group.MapPost("/jobs/{id:guid}/retry", RetryJob).WithName("AdminRetryJob");
        group.MapGet("/ai-usage", AiUsage).WithName("AdminAiUsage");
        return app;
    }

    /// <param name="status">Defaults to dead jobs, the ones that need a person.</param>
    private static async Task<Results<Ok<List<AdminJobResponse>>, ValidationProblem>> ListJobs(
        string? status,
        IPlatformDb platformDb,
        CancellationToken cancellationToken)
    {
        var wanted = JobStatus.Dead;
        if (status is not null && (!Enum.TryParse(status, ignoreCase: true, out wanted) || !Enum.IsDefined(wanted)))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["status"] = [ValidationCodes.Unsupported] });
        }

        await using var db = platformDb.Create();
        var jobs = await db.Jobs.AsNoTracking()
            .Where(j => j.Status == wanted)
            .OrderByDescending(j => j.UpdatedAt)
            .Take(200)
            .Select(j => new AdminJobResponse(j.Id, j.AgencyId, j.Type, j.Status, j.Attempts, j.MaxAttempts, j.LastError, j.CreatedAt, j.RunAfter, j.FinishedAt))
            .ToListAsync(cancellationToken);
        return TypedResults.Ok(jobs);
    }

    /// <summary>Puts a failed or dead job back in the queue with fresh attempts.</summary>
    private static async Task<Results<NoContent, NotFound, ProblemHttpResult>> RetryJob(
        Guid id,
        IPlatformDb platformDb,
        AuditLog audit,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        await using var db = platformDb.Create();
        var job = await db.Jobs.SingleOrDefaultAsync(j => j.Id == id, cancellationToken);
        if (job is null)
        {
            return TypedResults.NotFound();
        }

        if (job.Status is not (JobStatus.Failed or JobStatus.Dead))
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, AdminErrorCodes.JobNotRetryable, "Only failed or dead jobs can be retried.");
        }

        var now = time.GetUtcNow();
        var before = new { job.Status, job.Attempts, job.LastError };
        job.Status = JobStatus.Queued;
        job.Attempts = 0;
        job.RunAfter = now;
        job.FinishedAt = null;
        job.UpdatedAt = now;
        if (job.AgencyId is { } agencyId)
        {
            audit.Record(db, "admin.job_retried", "job", job.Id.ToString(), before, new { job.Status }, agencyId: agencyId, byPlatformAdmin: true);
        }

        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.NoContent();
    }

    private static async Task<Ok<List<AdminAiUsageResponse>>> AiUsage(IPlatformDb platformDb, TimeProvider time, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var monthStart = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero);
        await using var db = platformDb.Create();
        var usage = await db.AiCalls.AsNoTracking()
            .Where(c => c.CreatedAt >= monthStart)
            .GroupBy(c => c.AgencyId)
            .Select(g => new
            {
                AgencyId = g.Key,
                Calls = g.Count(),
                Failed = g.Count(c => c.Outcome == AiCallOutcome.Failed),
                Refused = g.Count(c => c.Outcome == AiCallOutcome.BudgetExceeded),
                Cost = g.Sum(c => c.CostUsd),
            })
            .ToListAsync(cancellationToken);
        var names = await db.Agencies.AsNoTracking().ToDictionaryAsync(a => a.Id, a => a.Name, cancellationToken);
        return TypedResults.Ok(usage
            .Select(u => new AdminAiUsageResponse(u.AgencyId, names.GetValueOrDefault(u.AgencyId, "?"), u.Calls, u.Failed, u.Refused, u.Cost))
            .OrderByDescending(u => u.CostUsd)
            .ToList());
    }
}
