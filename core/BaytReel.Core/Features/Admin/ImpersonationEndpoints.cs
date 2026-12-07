using BaytReel.Core.Audit;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Features.Agencies;
using BaytReel.Core.Tenancy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace BaytReel.Core.Features.Admin;

public sealed record StartImpersonationRequest(string? Reason);

public sealed record ImpersonationResponse(Guid Id, Guid AgencyId, string AgencyName, string Reason, DateTimeOffset StartedAt, DateTimeOffset ExpiresAt);

/// <summary>Who may view an agency as support, and the audit of what they looked at.</summary>
public static class ImpersonationAccess
{
    public const string ReadOnlyCode = "impersonation_read_only";

    public const int MinReasonLength = 10;

    /// <summary>The admin's active support view of this agency, if any; the admin must still be listed in config.</summary>
    public static async Task<Guid?> FindActiveAsync(HttpContext http, Guid userId, Guid agencyId)
    {
        var services = http.RequestServices;
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow();
        await using var db = services.GetRequiredService<IPlatformDb>().Create();
        var row = await (from i in db.Set<Impersonation>()
                         join u in db.Users on i.AdminUserId equals u.Id
                         where i.AdminUserId == userId && i.AgencyId == agencyId && i.EndedAt == null && i.ExpiresAt > now
                         orderby i.StartedAt descending
                         select new { i.Id, u.Email, u.PhoneNumber }).FirstOrDefaultAsync(http.RequestAborted);
        return row is not null && services.GetRequiredService<AdminAccess>().IsAdmin(row.Email, row.PhoneNumber) ? row.Id : null;
    }

    /// <summary>Method and path only (no query string, no body) go to the agency's audit log.</summary>
    public static async Task AuditRequestAsync(HttpContext http, Guid agencyId, Guid impersonationId)
    {
        var services = http.RequestServices;
        await using var db = services.GetRequiredService<IPlatformDb>().Create();
        services.GetRequiredService<AuditLog>().Record(db, "admin.impersonation_request", "impersonation", impersonationId.ToString(),
            after: new { Method = http.Request.Method, Path = http.Request.Path.Value }, agencyId: agencyId, byPlatformAdmin: true);
        await db.SaveChangesAsync(http.RequestAborted);
    }

    /// <summary>The admin's open support views, one per agency, oldest first (the order of the side menu).</summary>
    public static async Task<List<ImpersonationResponse>> ListForAsync(CoreDbContext db, Guid userId, DateTimeOffset now, CancellationToken cancellationToken) =>
        await (from i in db.Set<Impersonation>()
               join a in db.Agencies on i.AgencyId equals a.Id
               where i.AdminUserId == userId && i.EndedAt == null && i.ExpiresAt > now
               orderby i.StartedAt
               select new ImpersonationResponse(i.Id, i.AgencyId, a.Name, i.Reason, i.StartedAt, i.ExpiresAt))
            .ToListAsync(cancellationToken);
}

/// <summary>Start and stop a support view of an agency (architecture §9, "Admin impersonation").</summary>
public static class ImpersonationEndpoints
{
    public static IEndpointRouteBuilder MapImpersonationEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/admin").WithTags("Admin").RequirePlatformAdmin();
        group.MapPost("/agencies/{id:guid}/impersonation", Start).WithName("AdminStartImpersonation");
        group.MapDelete("/impersonation", StopAll).WithName("AdminStopAllImpersonations");
        group.MapDelete("/impersonation/{id:guid}", Stop).WithName("AdminStopImpersonation");
        return app;
    }

    private static async Task<Results<Created<ImpersonationResponse>, ValidationProblem, ProblemHttpResult>> Start(
        Guid id,
        StartImpersonationRequest request,
        ITenantContext tenant,
        IPlatformDb platformDb,
        AuditLog audit,
        IOptions<ImpersonationOptions> options,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var reason = request.Reason?.Trim() ?? "";
        if (reason.Length == 0 || reason.Length < ImpersonationAccess.MinReasonLength || reason.Length > 500)
        {
            var code = reason.Length == 0 ? ValidationCodes.Required : reason.Length > 500 ? ValidationCodes.TooLong : ValidationCodes.TooShort;
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["reason"] = [code] });
        }

        await using var db = platformDb.Create();
        var agency = await db.Agencies.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id && a.Status == AgencyStatus.Active, cancellationToken);
        if (agency is null)
        {
            return Problems.NotFound();
        }

        var now = time.GetUtcNow();
        var adminId = tenant.UserId!.Value;

        // Several agencies can be open at once, but one view per agency: a new one replaces it.
        foreach (var open in await db.Set<Impersonation>().Where(i => i.AdminUserId == adminId && i.AgencyId == id && i.EndedAt == null).ToListAsync(cancellationToken))
        {
            open.EndedAt = now;
            audit.Record(db, "admin.impersonation_ended", "impersonation", open.Id.ToString(), agencyId: open.AgencyId, byPlatformAdmin: true);
        }

        var impersonation = new Impersonation
        {
            Id = Guid.CreateVersion7(now),
            AdminUserId = adminId,
            AgencyId = id,
            Reason = reason,
            StartedAt = now,
            ExpiresAt = now + options.Value.Lifetime,
        };
        db.Add(impersonation);
        audit.Record(db, "admin.impersonation_started", "impersonation", impersonation.Id.ToString(),
            after: new { impersonation.ExpiresAt, ReadOnly = true }, reason: reason, agencyId: id, byPlatformAdmin: true);
        await db.SaveChangesAsync(cancellationToken);

        return TypedResults.Created($"/api/admin/impersonation",
            new ImpersonationResponse(impersonation.Id, id, agency.Name, reason, now, impersonation.ExpiresAt));
    }

    /// <summary>Ends one support view; the others stay open.</summary>
    private static Task<NoContent> Stop(Guid id, ITenantContext tenant, IPlatformDb platformDb, AuditLog audit, TimeProvider time, CancellationToken cancellationToken) =>
        EndAsync(id, tenant, platformDb, audit, time, cancellationToken);

    private static Task<NoContent> StopAll(ITenantContext tenant, IPlatformDb platformDb, AuditLog audit, TimeProvider time, CancellationToken cancellationToken) =>
        EndAsync(null, tenant, platformDb, audit, time, cancellationToken);

    private static async Task<NoContent> EndAsync(Guid? id, ITenantContext tenant, IPlatformDb platformDb, AuditLog audit, TimeProvider time, CancellationToken cancellationToken)
    {
        await using var db = platformDb.Create();
        var now = time.GetUtcNow();
        var open = db.Set<Impersonation>().Where(i => i.AdminUserId == tenant.UserId && i.EndedAt == null);
        if (id is not null)
        {
            open = open.Where(i => i.Id == id);
        }

        foreach (var view in await open.ToListAsync(cancellationToken))
        {
            view.EndedAt = now;
            audit.Record(db, "admin.impersonation_ended", "impersonation", view.Id.ToString(), agencyId: view.AgencyId, byPlatformAdmin: true);
        }

        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.NoContent();
    }
}
