using BaytReel.Core.Audit;
using BaytReel.Core.Checks;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Jobs;
using BaytReel.Core.Products;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Web;
using BaytReel.Fix.Data;
using BaytReel.Fix.Proposals;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Fix.AiReview;

/// <param name="Limit">Review at most this many listings (a sample); empty for all.</param>
public sealed record StartAiReviewRequest(int? Limit);

public sealed record AiReviewRunResponse(
    Guid Id,
    AiReviewStatus Status,
    int? Limit,
    int Listings,
    int Unchanged,
    int Raised,
    int Failed,
    string? Error,
    string? RequestedByName,
    DateTimeOffset RequestedAt,
    DateTimeOffset? SubmittedAt,
    DateTimeOffset? CompletedAt);

/// <summary>The latest AI review of the agency, if any.</summary>
public sealed record AiReviewOverview(AiReviewRunResponse? Latest);

/// <summary>
/// The Run (architecture §4.8): one action for staff that runs the rule checks and the AI review together, for all
/// active listings or a sample; everyone in the agency sees how it's going. What both find is one list of findings.
/// </summary>
public static class AiReviewEndpoints
{
    public const int MaxLimit = 100_000;

    /// <summary>A review is already queued or waiting for the AI.</summary>
    public const string Running = "ai_review_running";

    public static IEndpointRouteBuilder MapAiReviewEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/fix/ai-review").WithTags("Fix").RequireAgency().RequireProduct(Product.Fix);
        group.MapGet("", Get).WithName("FixAiReview");
        group.MapPost("", Start).RequireAgency(MemberRole.Staff).WithName("FixStartAiReview");
        return app;
    }

    private static async Task<Ok<AiReviewOverview>> Get(CoreDbContext core, FixDbContext fix, CancellationToken cancellationToken)
    {
        var latest = await fix.AiReviewRuns.AsNoTracking().OrderByDescending(r => r.RequestedAt).FirstOrDefaultAsync(cancellationToken);
        if (latest is null)
        {
            return TypedResults.Ok(new AiReviewOverview(null));
        }

        var names = await ProposalEndpoints.NamesAsync(core, [latest.RequestedByUserId], cancellationToken);
        return TypedResults.Ok(new AiReviewOverview(Response(latest, names)));
    }

    private static async Task<Results<Ok<AiReviewRunResponse>, ValidationProblem, ProblemHttpResult>> Start(
        StartAiReviewRequest? request,
        CoreDbContext core,
        FixDbContext fix,
        IJobQueue queue,
        ITenantContext tenant,
        AuditLog audit,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (request?.Limit is { } limit && limit is < 1 or > MaxLimit)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["limit"] = [ValidationCodes.OutOfRange] });
        }

        if (await fix.AiReviewRuns.AnyAsync(r => r.Status == AiReviewStatus.Queued || r.Status == AiReviewStatus.Submitted, cancellationToken))
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, Running, "An AI review is already running.");
        }

        var now = time.GetUtcNow();
        var run = new AiReviewRun
        {
            Id = Guid.CreateVersion7(now),
            Status = AiReviewStatus.Queued,
            Limit = request?.Limit,
            RequestedByUserId = tenant.UserId!.Value,
            RequestedAt = now,
        };

        await using var transaction = await core.BeginSharedTransactionAsync(fix, cancellationToken);
        fix.AiReviewRuns.Add(run);
        await fix.SaveChangesAsync(cancellationToken);
        // One Run: the rule checks and the AI review start together; staff never choose between them. The AI's answers
        // come hours later and are kept only for fields the rules did not already raise (CollectAiReviewHandler).
        await queue.EnqueueAsync(new CheckListings(), new EnqueueOptions { IdempotencyKey = $"fix-run-checks-{run.Id:N}" }, cancellationToken);
        await queue.EnqueueAsync(new SubmitAiReview(run.Id), new EnqueueOptions { IdempotencyKey = $"fix-ai-review-{run.Id:N}" }, cancellationToken);
        audit.Record(core, "fix.ai_review_started", "fix_ai_review_run", run.Id.ToString(), after: new { run.Limit });
        await core.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        var names = await ProposalEndpoints.NamesAsync(core, [run.RequestedByUserId], cancellationToken);
        return TypedResults.Ok(Response(run, names));
    }

    private static AiReviewRunResponse Response(AiReviewRun run, IReadOnlyDictionary<Guid, string?> names) => new(
        run.Id, run.Status, run.Limit, run.Listings, run.Unchanged, run.Raised, run.Failed, run.Error,
        names.GetValueOrDefault(run.RequestedByUserId), run.RequestedAt, run.SubmittedAt, run.CompletedAt);
}
