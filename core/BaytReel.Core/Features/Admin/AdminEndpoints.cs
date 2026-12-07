using System.Text.RegularExpressions;
using BaytReel.Core.Audit;
using BaytReel.Core.Checks;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Features.Agencies;
using BaytReel.Core.Features.Auth;
using BaytReel.Core.Features.Members;
using BaytReel.Core.Listings;
using BaytReel.Core.Products;
using BaytReel.Core.Tenancy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using BaytReel.Core.Storage;
using Microsoft.Extensions.Options;

namespace BaytReel.Core.Features.Admin;

public sealed record AdminAgencyResponse(Guid Id, string Name, string Slug, AgencyStatus Status, int Members, IReadOnlyList<Product> Products, DateTimeOffset CreatedAt)
{
    public int ActiveListings { get; init; }

    public int OpenFindings { get; init; }

    /// <summary>How many users the agency may have; null means no limit.</summary>
    public int? MaxUsers { get; init; }

    /// <summary>The code people type to join the agency when they create their account.</summary>
    public string? SignUpCode { get; init; }
}

/// <summary>An agency starts with no users: its people create their accounts with its code (architecture §4.2).</summary>
public sealed record CreateAgencyRequest(string? Name, string? Slug, IReadOnlyList<Product>? Products, int? MaxUsers = null);

public sealed record SetProductRequest(bool Enabled, string? Plan, Dictionary<string, decimal>? Limits, DateTimeOffset? StartsAt, DateTimeOffset? EndsAt);

public sealed record AgencyCodeResponse(string SignUpCode);

public static class AdminErrorCodes
{
    public const string SlugTaken = "slug_taken";
    public const string JobNotRetryable = "job_not_retryable";
    public const string ConfirmNameMismatch = "confirm_name_mismatch";
    public const string AgencyBusy = "agency_busy";
}

/// <summary>Platform admin: set up agencies and their products. Every change is in the agency's audit log.</summary>
public static partial class AdminEndpoints
{
    public static IEndpointRouteBuilder MapAdminEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/admin").WithTags("Admin").RequirePlatformAdmin();
        group.MapGet("/agencies", ListAgencies).WithName("AdminListAgencies");
        group.MapPost("/agencies", CreateAgency).WithName("AdminCreateAgency");
        group.MapPut("/agencies/{id:guid}/products/{product}", SetProduct).WithName("AdminSetProduct");
        group.MapDelete("/agencies/{id:guid}", DeleteAgency).WithName("AdminDeleteAgency");
        group.MapPost("/agencies/{id:guid}/code", NewCode).WithName("AdminNewAgencyCode");
        return app;
    }

    private static async Task<Ok<List<AdminAgencyResponse>>> ListAgencies(IPlatformDb platformDb, TimeProvider time, CancellationToken cancellationToken)
    {
        await using var db = platformDb.Create();
        var now = time.GetUtcNow();
        var agencies = await db.Agencies.AsNoTracking().OrderBy(a => a.Name).ToListAsync(cancellationToken);
        var members = await db.Memberships.GroupBy(m => m.AgencyId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, cancellationToken);
        var products = (await db.AgencyProducts.AsNoTracking().ToListAsync(cancellationToken))
            .Where(p => p.IsActiveAt(now)).ToLookup(p => p.AgencyId, p => p.Product);
        var listings = await db.Listings.Where(l => l.Status == ListingStatus.Active)
            .GroupBy(l => l.AgencyId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, cancellationToken);
        var findings = await db.Findings.Where(f => f.Status == FindingStatus.Open)
            .GroupBy(f => f.AgencyId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, cancellationToken);
        return TypedResults.Ok(agencies
            .Select(a => new AdminAgencyResponse(a.Id, a.Name, a.Slug, a.Status, members.GetValueOrDefault(a.Id), products[a.Id].Order().ToList(), a.CreatedAt)
            {
                ActiveListings = listings.GetValueOrDefault(a.Id),
                OpenFindings = findings.GetValueOrDefault(a.Id),
                MaxUsers = a.MaxUsers,
                SignUpCode = a.SignUpCode,
            })
            .ToList());
    }

    private static async Task<Results<Created<AdminAgencyResponse>, ValidationProblem, ProblemHttpResult>> CreateAgency(
        CreateAgencyRequest request,
        IPlatformDb platformDb,
        AuditLog audit,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        var name = request.Name?.Trim() ?? "";
        if (name.Length == 0) errors["name"] = [ValidationCodes.Required];
        else if (name.Length > 120) errors["name"] = [ValidationCodes.TooLong];

        var slug = request.Slug?.Trim().ToLowerInvariant() ?? "";
        if (slug.Length is < 3 or > 40 || !SlugPattern().IsMatch(slug)) errors["slug"] = [ValidationCodes.Unsupported];

        if (request.MaxUsers is < 1 or > MemberEndpoints.MaxUserLimit) errors["maxUsers"] = [ValidationCodes.OutOfRange];

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        await using var db = platformDb.Create();
        if (await db.Agencies.AnyAsync(a => a.Slug == slug, cancellationToken))
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, AdminErrorCodes.SlugTaken, "This slug is taken.");
        }

        var now = time.GetUtcNow();
        var agency = new Agency
        {
            Id = Guid.CreateVersion7(now), Name = name, Slug = slug, MaxUsers = request.MaxUsers, SignUpCode = AgencyCodes.New(slug), CreatedAt = now,
        };
        db.Agencies.Add(agency);
        db.AgencyProfiles.Add(new AgencyProfile { AgencyId = agency.Id, DisplayNameEn = name, UpdatedAt = now });
        var products = (request.Products ?? []).Distinct().Order().ToList();
        foreach (var product in products)
        {
            db.AgencyProducts.Add(new AgencyProduct { AgencyId = agency.Id, Product = product, Enabled = true, StartsAt = now });
        }

        audit.Record(db, "admin.agency_created", "agency", agency.Id.ToString(),
            after: new { agency.Name, agency.Slug, agency.MaxUsers, Products = products }, agencyId: agency.Id, byPlatformAdmin: true);
        await db.SaveChangesAsync(cancellationToken);

        return TypedResults.Created($"/api/admin/agencies/{agency.Id}",
            new AdminAgencyResponse(agency.Id, agency.Name, agency.Slug, agency.Status, 0, products, agency.CreatedAt)
            {
                MaxUsers = agency.MaxUsers,
                SignUpCode = agency.SignUpCode,
            });
    }

    /// <summary>Replaces the agency's sign-up code; the old one stops working. People already in keep their access.</summary>
    private static async Task<Results<Ok<AgencyCodeResponse>, ProblemHttpResult>> NewCode(
        Guid id, IPlatformDb platformDb, AuditLog audit, CancellationToken cancellationToken)
    {
        await using var db = platformDb.Create();
        var agency = await db.Agencies.SingleOrDefaultAsync(a => a.Id == id, cancellationToken);
        if (agency is null)
        {
            return Problems.NotFound();
        }

        agency.SignUpCode = AgencyCodes.New(agency.Slug);
        // The code itself stays out of the log: it lets people in.
        audit.Record(db, "admin.agency_code_replaced", "agency", id.ToString(), agencyId: id, byPlatformAdmin: true);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(new AgencyCodeResponse(agency.SignUpCode));
    }

    /// <summary>
    /// Deletes an agency and everything it owns (listings, sources, findings, members, jobs, files).
    /// The admin types the agency's name to confirm (<c>?confirmName=</c>); refused while one of its jobs runs.
    /// </summary>
    private static async Task<Results<NoContent, ProblemHttpResult>> DeleteAgency(
        Guid id, string? confirmName, IPlatformDb platformDb, S3Store storage, AuditLog audit, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        await using var db = platformDb.Create();
        var agency = await db.Agencies.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id, cancellationToken);
        if (agency is null)
        {
            return Problems.NotFound();
        }

        if (!string.Equals(confirmName?.Trim(), agency.Name, StringComparison.Ordinal))
        {
            return Problems.WithCode(StatusCodes.Status400BadRequest, AdminErrorCodes.ConfirmNameMismatch, "Type the agency's name exactly to delete it.");
        }

        var running = await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM core.jobs WHERE agency_id = {id} AND status = 'Running'
            """).SingleAsync(cancellationToken);
        if (running > 0)
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, AdminErrorCodes.AgencyBusy, "A job of this agency is running; try again when it has finished.");
        }

        await using (var tx = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            var rows = await AgencyDeletion.DeleteRowsAsync(db, id, cancellationToken);
            await db.Agencies.Where(a => a.Id == id).ExecuteDeleteAsync(cancellationToken);
            // Kept with the platform's entries (no agency), so the deletion stays on record.
            audit.Record(db, "admin.agency_deleted", "agency", id.ToString(),
                before: new { agency.Name, agency.Slug, RowsDeleted = rows }, agencyId: Guid.Empty, byPlatformAdmin: true);
            await db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
        }

        try
        {
            await AgencyDeletion.DeleteFilesAsync(storage, id, CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            loggers.CreateLogger(typeof(AdminEndpoints)).LogWarning(ex, "Files of deleted agency {AgencyId} couldn't all be deleted", id);
        }

        return TypedResults.NoContent();
    }

    private static async Task<Results<NoContent, ValidationProblem, ProblemHttpResult>> SetProduct(
        Guid id, string product, SetProductRequest request, IPlatformDb platformDb, AuditLog audit, CancellationToken cancellationToken)
    {
        // Lowercase on the wire, like every enum.
        if (!Enum.TryParse<Product>(product, ignoreCase: true, out var parsed) || !Enum.IsDefined(parsed) || product.Any(char.IsDigit))
        {
            return Problems.NotFound();
        }

        if (request.StartsAt is { } s && request.EndsAt is { } e && e <= s)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["endsAt"] = [ValidationCodes.OutOfRange] });
        }

        await using var db = platformDb.Create();
        if (!await db.Agencies.AnyAsync(a => a.Id == id, cancellationToken))
        {
            return Problems.NotFound();
        }

        var row = await db.AgencyProducts.SingleOrDefaultAsync(p => p.AgencyId == id && p.Product == parsed, cancellationToken);
        var before = row is null ? null : new { row.Enabled, row.Plan, row.Limits, row.StartsAt, row.EndsAt };
        if (row is null)
        {
            row = new AgencyProduct { AgencyId = id, Product = parsed };
            db.AgencyProducts.Add(row);
        }

        row.Enabled = request.Enabled;
        row.Plan = string.IsNullOrWhiteSpace(request.Plan) ? row.Plan : request.Plan.Trim();
        row.Limits = request.Limits ?? row.Limits;
        row.StartsAt = request.StartsAt;
        row.EndsAt = request.EndsAt;
        audit.Record(db, "admin.product_set", "agency_product", parsed.ToString(), before,
            new { row.Enabled, row.Plan, row.Limits, row.StartsAt, row.EndsAt }, agencyId: id, byPlatformAdmin: true);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.NoContent();
    }

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex SlugPattern();
}
