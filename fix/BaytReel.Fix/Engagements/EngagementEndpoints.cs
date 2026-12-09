using BaytReel.Core.Audit;
using BaytReel.Core.Checks;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Features.Admin;
using BaytReel.Core.Listings;
using BaytReel.Core.Products;
using BaytReel.Core.Sources;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Web;
using BaytReel.Fix.Data;
using BaytReel.Fix.Proposals;
using BaytReel.Fix.Report;
using BaytReel.Fix.Verification;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BaytReel.Fix.Engagements;

public static class EngagementRules
{
    public const int MaxScopeLength = 200;
    public const int MaxNotesLength = 1000;
    public const int MaxPriceUsd = 10_000_000;
}

public static class EngagementErrorCodes
{
    /// <summary>The agency already has an open engagement; close or cancel it first.</summary>
    public const string EngagementOpen = "engagement_open";

    /// <summary>The engagement is closed or cancelled and can't change.</summary>
    public const string EngagementClosed = "engagement_closed";
}

/// <summary>The steps of a cleanup, in order (the overview's stepper).</summary>
public enum EngagementStage
{
    Run,
    Review,
    Export,
    Verify,
    Report,
}

public enum StageState
{
    Done,
    Now,
    Todo,
}

public sealed record StageResponse(EngagementStage Stage, StageState State);

/// <param name="QuotedPriceUsd">Money is for platform admins only: null for agency users, shown in a support view.</param>
/// <param name="AgreedPriceUsd">Null for agency users, shown in a support view.</param>
/// <param name="Notes">The admin's notes on the deal: null for agency users, shown in a support view.</param>
public sealed record EngagementResponse(
    Guid Id,
    EngagementStatus Status,
    string Scope,
    int Listings,
    int? QuotedPriceUsd,
    int? AgreedPriceUsd,
    bool IncludesReRun,
    string? Notes,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ClosedAt,
    IReadOnlyList<StageResponse> Stages,
    FixReport? ClosingReport);

/// <summary>The agency's open engagement, else its latest one; null before any.</summary>
public sealed record EngagementOverview(EngagementResponse? Current);

public sealed record EngagementRequest(string? Scope, int? AgreedPriceUsd, bool IncludesReRun = false, string? Notes = null);

/// <param name="Cancel">Called off: no closing report is kept.</param>
public sealed record CloseEngagementRequest(bool Cancel = false);

/// <summary>What a platform admin sees to quote and run an agency's cleanup.</summary>
public sealed record AdminFixResponse(
    int ActiveListings,
    DateTimeOffset? LastCompleteSyncAt,
    FixQuote Quote,
    EngagementResponse? Current,
    IReadOnlyList<EngagementResponse> Past);

/// <summary>
/// Fix engagements (architecture §5, step 1). A platform admin quotes from the active listing count and the price
/// table, records the agreed scope and price, edits it while open, and closes it, which keeps a copy of the summary
/// report. Every admin change is audited in the agency's log. The agency sees its engagement and where the cleanup
/// stands (run, review, export, verify, report). The price, quote and notes are a financial matter: agency users never
/// get them (the response leaves them out); only a platform admin does, in the admin panel or a support view.
/// </summary>
public static class EngagementEndpoints
{
    public static IEndpointRouteBuilder MapEngagementEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGroup("/api/fix").WithTags("Fix").RequireAgency().RequireProduct(Product.Fix)
            .MapGet("/engagement", Get).WithName("FixEngagement");

        var admin = app.MapGroup("/api/admin/agencies/{agencyId:guid}/fix").WithTags("Admin").RequirePlatformAdmin();
        admin.MapGet("", AdminGet).WithName("AdminFix");
        admin.MapPost("/engagements", Create).WithName("AdminCreateFixEngagement");
        admin.MapPut("/engagements/{id:guid}", Update).WithName("AdminUpdateFixEngagement");
        admin.MapPost("/engagements/{id:guid}/close", Close).WithName("AdminCloseFixEngagement");
        return app;
    }

    private static async Task<Ok<EngagementOverview>> Get(CoreDbContext core, FixDbContext fix, ITenantContext tenant, CancellationToken cancellationToken)
    {
        var current = await CurrentAsync(fix, cancellationToken);
        // Only a platform admin's support view (the Viewer role) sees money; agency staff never do.
        var showPrice = tenant.Role == MemberRole.Viewer;
        return TypedResults.Ok(new EngagementOverview(current is null ? null : await ResponseAsync(current, core, fix, showPrice, cancellationToken)));
    }

    private static async Task<Results<Ok<AdminFixResponse>, ProblemHttpResult>> AdminGet(
        Guid agencyId,
        AdminAgencyScope scope,
        CoreDbContext core,
        FixDbContext fix,
        IOptions<FixPricingOptions> pricing,
        CancellationToken cancellationToken)
    {
        if (!await scope.EnterAsync(agencyId, Product.Fix, cancellationToken))
        {
            return Problems.NotFound();
        }

        return TypedResults.Ok(await AdminResponseAsync(core, fix, pricing.Value, cancellationToken));
    }

    private static async Task<Results<Ok<AdminFixResponse>, ValidationProblem, ProblemHttpResult>> Create(
        Guid agencyId,
        EngagementRequest request,
        AdminAgencyScope scope,
        CoreDbContext core,
        FixDbContext fix,
        ITenantContext tenant,
        AuditLog audit,
        IOptions<FixPricingOptions> pricing,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (!await scope.EnterAsync(agencyId, Product.Fix, cancellationToken))
        {
            return Problems.NotFound();
        }

        if (Validate(request) is { } errors)
        {
            return TypedResults.ValidationProblem(errors);
        }

        if (await fix.Engagements.AnyAsync(e => e.Status == EngagementStatus.Agreed, cancellationToken))
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, EngagementErrorCodes.EngagementOpen, "This agency already has an open cleanup.");
        }

        var listings = await ActiveListingsAsync(core, cancellationToken);
        var now = time.GetUtcNow();
        var engagement = new FixEngagement
        {
            Id = Guid.CreateVersion7(now),
            Scope = request.Scope!.Trim(),
            Listings = listings,
            QuotedPriceUsd = FixPricing.Quote(listings, pricing.Value).PriceUsd,
            AgreedPriceUsd = request.AgreedPriceUsd!.Value,
            IncludesReRun = request.IncludesReRun,
            Notes = Clean(request.Notes),
            CreatedByUserId = tenant.UserId!.Value,
            CreatedAt = now,
        };

        await using var transaction = await core.BeginSharedTransactionAsync(fix, cancellationToken);
        fix.Engagements.Add(engagement);
        try
        {
            await fix.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Another admin agreed one at the same moment; the unique index keeps it to one.
            return Problems.WithCode(StatusCodes.Status409Conflict, EngagementErrorCodes.EngagementOpen, "This agency already has an open cleanup.");
        }

        audit.Record(core, "fix.engagement_agreed", "fix_engagement", engagement.Id.ToString(), after: Snapshot(engagement), byPlatformAdmin: true);
        await core.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return TypedResults.Ok(await AdminResponseAsync(core, fix, pricing.Value, cancellationToken));
    }

    private static async Task<Results<Ok<AdminFixResponse>, ValidationProblem, ProblemHttpResult>> Update(
        Guid agencyId,
        Guid id,
        EngagementRequest request,
        AdminAgencyScope scope,
        CoreDbContext core,
        FixDbContext fix,
        AuditLog audit,
        IOptions<FixPricingOptions> pricing,
        CancellationToken cancellationToken)
    {
        if (!await scope.EnterAsync(agencyId, Product.Fix, cancellationToken))
        {
            return Problems.NotFound();
        }

        var engagement = await fix.Engagements.SingleOrDefaultAsync(e => e.Id == id, cancellationToken);
        if (engagement is null)
        {
            return Problems.NotFound();
        }

        if (Validate(request) is { } errors)
        {
            return TypedResults.ValidationProblem(errors);
        }

        if (engagement.Status != EngagementStatus.Agreed)
        {
            return Closed();
        }

        var before = Snapshot(engagement);
        engagement.Scope = request.Scope!.Trim();
        engagement.AgreedPriceUsd = request.AgreedPriceUsd!.Value;
        engagement.IncludesReRun = request.IncludesReRun;
        engagement.Notes = Clean(request.Notes);

        await using var transaction = await core.BeginSharedTransactionAsync(fix, cancellationToken);
        await fix.SaveChangesAsync(cancellationToken);
        audit.Record(core, "fix.engagement_updated", "fix_engagement", id.ToString(), before: before, after: Snapshot(engagement), byPlatformAdmin: true);
        await core.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return TypedResults.Ok(await AdminResponseAsync(core, fix, pricing.Value, cancellationToken));
    }

    private static async Task<Results<Ok<AdminFixResponse>, ProblemHttpResult>> Close(
        Guid agencyId,
        Guid id,
        CloseEngagementRequest? request,
        AdminAgencyScope scope,
        CoreDbContext core,
        FixDbContext fix,
        ITenantContext tenant,
        AuditLog audit,
        IOptions<FixPricingOptions> pricing,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        if (!await scope.EnterAsync(agencyId, Product.Fix, cancellationToken))
        {
            return Problems.NotFound();
        }

        var engagement = await fix.Engagements.SingleOrDefaultAsync(e => e.Id == id, cancellationToken);
        if (engagement is null)
        {
            return Problems.NotFound();
        }

        if (engagement.Status != EngagementStatus.Agreed)
        {
            return Closed();
        }

        var cancel = request?.Cancel == true;
        engagement.Status = cancel ? EngagementStatus.Cancelled : EngagementStatus.Closed;
        engagement.ClosedAt = time.GetUtcNow();
        engagement.ClosedByUserId = tenant.UserId;
        engagement.ClosingReport = cancel ? null : await ReportEndpoints.BuildAsync(core, fix, time, cancellationToken);

        await using var transaction = await core.BeginSharedTransactionAsync(fix, cancellationToken);
        await fix.SaveChangesAsync(cancellationToken);
        audit.Record(core, cancel ? "fix.engagement_cancelled" : "fix.engagement_closed", "fix_engagement", id.ToString(),
            after: engagement.ClosingReport is { } report ? new { report.Totals } : null, byPlatformAdmin: true);
        await core.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return TypedResults.Ok(await AdminResponseAsync(core, fix, pricing.Value, cancellationToken));
    }

    private static Dictionary<string, string[]>? Validate(EngagementRequest request)
    {
        var errors = new Dictionary<string, string[]>();
        var scope = request.Scope?.Trim();
        if (string.IsNullOrEmpty(scope))
        {
            errors["scope"] = [ValidationCodes.Required];
        }
        else if (scope.Length > EngagementRules.MaxScopeLength)
        {
            errors["scope"] = [ValidationCodes.TooLong];
        }

        if (request.AgreedPriceUsd is null)
        {
            errors["agreedPriceUsd"] = [ValidationCodes.Required];
        }
        else if (request.AgreedPriceUsd is < 0 or > EngagementRules.MaxPriceUsd)
        {
            errors["agreedPriceUsd"] = [ValidationCodes.OutOfRange];
        }

        if (request.Notes?.Trim().Length > EngagementRules.MaxNotesLength)
        {
            errors["notes"] = [ValidationCodes.TooLong];
        }

        return errors.Count > 0 ? errors : null;
    }

    private static string? Clean(string? notes) => string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();

    private static object Snapshot(FixEngagement e) => new { e.Scope, e.Listings, e.QuotedPriceUsd, e.AgreedPriceUsd, e.IncludesReRun, e.Notes };

    private static ProblemHttpResult Closed() =>
        Problems.WithCode(StatusCodes.Status409Conflict, EngagementErrorCodes.EngagementClosed, "This cleanup is closed.");

    private static Task<int> ActiveListingsAsync(CoreDbContext core, CancellationToken cancellationToken) =>
        core.Listings.AsNoTracking().CountAsync(l => l.Status == ListingStatus.Active, cancellationToken);

    /// <summary>The open engagement, else the latest one.</summary>
    private static Task<FixEngagement?> CurrentAsync(FixDbContext fix, CancellationToken cancellationToken) =>
        fix.Engagements.AsNoTracking()
            .OrderBy(e => e.Status == EngagementStatus.Agreed ? 0 : 1).ThenByDescending(e => e.CreatedAt).ThenByDescending(e => e.ClosedAt)
            .FirstOrDefaultAsync(cancellationToken);

    private static async Task<AdminFixResponse> AdminResponseAsync(CoreDbContext core, FixDbContext fix, FixPricingOptions pricing, CancellationToken cancellationToken)
    {
        var listings = await ActiveListingsAsync(core, cancellationToken);
        var lastComplete = await core.SyncRuns.AsNoTracking().Where(r => r.Status == SyncRunStatus.Complete)
            .MaxAsync(r => r.FinishedAt, cancellationToken);
        var all = await fix.Engagements.AsNoTracking().OrderByDescending(e => e.CreatedAt).ThenByDescending(e => e.ClosedAt == null).ThenByDescending(e => e.ClosedAt).ToListAsync(cancellationToken);
        var open = all.FirstOrDefault(e => e.Status == EngagementStatus.Agreed);
        var past = new List<EngagementResponse>();
        foreach (var e in all.Where(e => e != open))
        {
            past.Add(await ResponseAsync(e, core, fix, true, cancellationToken));
        }

        return new AdminFixResponse(
            listings,
            lastComplete,
            FixPricing.Quote(listings, pricing),
            open is null ? null : await ResponseAsync(open, core, fix, true, cancellationToken),
            past);
    }

    private static async Task<EngagementResponse> ResponseAsync(FixEngagement e, CoreDbContext core, FixDbContext fix, bool showPrice, CancellationToken cancellationToken) =>
        new(
            e.Id,
            e.Status,
            e.Scope,
            e.Listings,
            showPrice ? e.QuotedPriceUsd : null,
            showPrice ? e.AgreedPriceUsd : null,
            e.IncludesReRun,
            showPrice ? e.Notes : null,
            e.CreatedAt,
            e.ClosedAt,
            await StagesAsync(e, core, fix, cancellationToken),
            e.ClosingReport);

    /// <summary>
    /// Where the cleanup stands, from what happened, not from what someone ticked: the run is done once a complete sync
    /// has finished (its checks follow it; the AI review is optional, started by staff, sometimes on a sample); the review once nothing is left to decide; the export once every approved fix
    /// was exported; verification once every exported fix was checked and none is waiting to go live; the report once
    /// the engagement is closed. The first step not done is the current one.
    /// </summary>
    private static async Task<IReadOnlyList<StageResponse>> StagesAsync(FixEngagement e, CoreDbContext core, FixDbContext fix, CancellationToken cancellationToken)
    {
        var done = new Dictionary<EngagementStage, bool>();
        if (e.Status != EngagementStatus.Agreed)
        {
            foreach (var stage in Enum.GetValues<EngagementStage>())
            {
                done[stage] = e.Status == EngagementStatus.Closed;
            }
        }
        else
        {
            var synced = await core.SyncRuns.AsNoTracking().AnyAsync(r => r.Status == SyncRunStatus.Complete, cancellationToken);
            var open = await core.Findings.AsNoTracking().AnyAsync(f => f.Status == FindingStatus.Open, cancellationToken);
            var decided = await fix.Proposals.AsNoTracking().AnyAsync(cancellationToken);
            var waiting = await fix.Proposals.AsNoTracking().AnyAsync(p => p.Status != ProposalStatus.Rejected && p.ExportId == null, cancellationToken);
            var verification = await VerificationEndpoints.SummaryAsync(fix, cancellationToken);

            done[EngagementStage.Run] = synced;
            done[EngagementStage.Review] = done[EngagementStage.Run] && decided && !open;
            done[EngagementStage.Export] = done[EngagementStage.Review] && !waiting && verification.Exported > 0;
            done[EngagementStage.Verify] = done[EngagementStage.Export] && verification.NotLive == 0 && verification.NotCheckedYet == 0;
            done[EngagementStage.Report] = false;
        }

        var current = Enum.GetValues<EngagementStage>().Cast<EngagementStage?>().FirstOrDefault(s => !done[s!.Value]);
        return Enum.GetValues<EngagementStage>()
            .Select(s => new StageResponse(s, done[s] ? StageState.Done : s == current ? StageState.Now : StageState.Todo))
            .ToList();
    }
}
