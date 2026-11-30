using System.Text.Json;
using BaytReel.Core.Checks;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Listings;
using BaytReel.Core.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Core.Features.Checks;

public sealed record FindingResponse(
    Guid Id,
    Guid ListingId,
    string? ListingRef,
    string? ListingTitle,
    string CheckCode,
    int CheckVersion,
    FindingKind Kind,
    FindingSeverity Severity,
    FindingSource Source,
    string? Field,
    string? CurrentValue,
    string? SuggestedValue,
    Dictionary<string, string> Params,
    Dictionary<string, JsonElement> Evidence,
    decimal? Confidence,
    FindingStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ClosedAt);

public sealed record FindingPage(IReadOnlyList<FindingResponse> Items, int Total, int Page, int PageSize);

public sealed record FindingCount(string CheckCode, FindingKind Kind, FindingSeverity Severity, int Count);

/// <summary>Open findings per check, kind and severity, and how many listings have at least one.</summary>
public sealed record FindingSummary(IReadOnlyList<FindingCount> Counts, int Listings);

/// <summary>Read-only view of the checks' findings. Approving, editing and rejecting come with Fix (Phase 1).</summary>
public static class FindingEndpoints
{
    public const int MaxPageSize = 100;

    public static IEndpointRouteBuilder MapFindingEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api").WithTags("Findings").RequireAgency();
        group.MapGet("/findings", List).WithName("ListFindings");
        group.MapGet("/findings/summary", Summary).WithName("GetFindingSummary");
        group.MapGet("/listings/{id:guid}/findings", ForListing).WithName("GetListingFindings");
        return app;
    }

    private static async Task<Results<Ok<FindingPage>, ValidationProblem>> List(
        CoreDbContext db,
        string? status,
        string? kind,
        string? severity,
        string? code,
        int page = 1,
        int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        var errors = new Dictionary<string, string[]>();
        var parsedStatus = Parse<FindingStatus>(status ?? "open", "status", errors);
        var parsedKind = kind is null ? null : Parse<FindingKind>(kind, "kind", errors);
        var parsedSeverity = severity is null ? null : Parse<FindingSeverity>(severity, "severity", errors);
        if (page < 1)
        {
            errors["page"] = [ValidationCodes.OutOfRange];
        }

        if (pageSize is < 1 or > MaxPageSize)
        {
            errors["pageSize"] = [ValidationCodes.OutOfRange];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        var query = db.Findings.AsNoTracking().Where(f => f.Status == parsedStatus!.Value);
        if (parsedKind is { } k)
        {
            query = query.Where(f => f.Kind == k);
        }

        if (parsedSeverity is { } s)
        {
            query = query.Where(f => f.Severity == s);
        }

        if (code is not null)
        {
            query = query.Where(f => f.CheckCode == code);
        }

        var total = await query.CountAsync(cancellationToken);
        var items = await Project(query.OrderBy(SeverityOrder).ThenByDescending(f => f.CreatedAt).ThenBy(f => f.Id)
                .Skip((page - 1) * pageSize).Take(pageSize), db)
            .ToListAsync(cancellationToken);
        return TypedResults.Ok(new FindingPage(items, total, page, pageSize));
    }

    private static async Task<Ok<FindingSummary>> Summary(CoreDbContext db, CancellationToken cancellationToken)
    {
        var open = db.Findings.AsNoTracking().Where(f => f.Status == FindingStatus.Open);
        var counts = await open
            .GroupBy(f => new { f.CheckCode, f.Kind, f.Severity })
            .Select(g => new FindingCount(g.Key.CheckCode, g.Key.Kind, g.Key.Severity, g.Count()))
            .ToListAsync(cancellationToken);
        var listings = await open.Select(f => f.ListingId).Distinct().CountAsync(cancellationToken);
        return TypedResults.Ok(new FindingSummary(
            counts.OrderBy(c => c.Severity).ThenByDescending(c => c.Count).ThenBy(c => c.CheckCode).ToList(), listings));
    }

    private static async Task<Results<Ok<List<FindingResponse>>, ProblemHttpResult>> ForListing(
        Guid id, CoreDbContext db, string? status, CancellationToken cancellationToken)
    {
        if (!await db.Listings.AnyAsync(l => l.Id == id, cancellationToken))
        {
            return Problems.NotFound();
        }

        var query = db.Findings.AsNoTracking().Where(f => f.ListingId == id);
        query = status == "all" ? query : query.Where(f => f.Status == FindingStatus.Open);
        var items = await Project(query.OrderBy(SeverityOrder).ThenBy(f => f.CheckCode).ThenBy(f => f.Id), db).ToListAsync(cancellationToken);
        return TypedResults.Ok(items);
    }

    /// <summary>Severity is stored as text; order it serious, missing, polish.</summary>
    private static readonly System.Linq.Expressions.Expression<Func<Finding, int>> SeverityOrder =
        f => f.Severity == FindingSeverity.Serious ? 0 : f.Severity == FindingSeverity.Missing ? 1 : 2;

    private static IQueryable<FindingResponse> Project(IQueryable<Finding> findings, CoreDbContext db) =>
        from f in findings
        join l in db.Listings on f.ListingId equals l.Id
        select new FindingResponse(f.Id, f.ListingId, l.Ref, l.Title, f.CheckCode, f.CheckVersion, f.Kind, f.Severity, f.Source,
            f.Field, f.CurrentValue, f.SuggestedValue, f.Params, f.Evidence, f.Confidence, f.Status, f.CreatedAt, f.ClosedAt);

    private static T? Parse<T>(string value, string name, Dictionary<string, string[]> errors) where T : struct, Enum
    {
        if (Enum.TryParse<T>(value.Replace("_", ""), ignoreCase: true, out var parsed) && Enum.IsDefined(parsed))
        {
            return parsed;
        }

        errors[name] = [ValidationCodes.Unsupported];
        return null;
    }
}
