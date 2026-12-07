using System.Security.Claims;
using BaytReel.Core.Audit;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Features.Admin;
using BaytReel.Core.Tenancy;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Core.Features.Auth;

public sealed record SessionResponse(Guid Id, string Device, DateTimeOffset CreatedAt, DateTimeOffset LastSeenAt, bool Current);

/// <summary>Sign out, see where you're signed in, and end other sessions; admins can end all of a user's sessions.</summary>
public static class SessionEndpoints
{
    /// <summary>How often a session's "last seen" is written (not on every request).</summary>
    private static readonly TimeSpan LastSeenEvery = TimeSpan.FromMinutes(5);

    public static IEndpointRouteBuilder MapSessionEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/auth/sign-out", SignOut).WithTags("Auth").RequireAuthorization().WithName("SignOut");
        var me = app.MapGroup("/api/me/sessions").WithTags("Auth").RequireAuthorization();
        me.MapGet("", List).WithName("ListMySessions");
        me.MapDelete("/{id:guid}", Revoke).WithName("RevokeMySession");
        me.MapDelete("", RevokeOthers).WithName("RevokeMyOtherSessions");
        app.MapDelete("/api/admin/users/{userId:guid}/sessions", AdminRevokeAll).WithTags("Admin").RequirePlatformAdmin().WithName("AdminRevokeUserSessions");
        return app;
    }

    /// <summary>
    /// Runs after the token's signature and lifetime check: the session must still exist, belong to
    /// the token's user, and be neither revoked nor expired.
    /// </summary>
    public static async Task ValidateAsync(TokenValidatedContext context)
    {
        var principal = context.Principal;
        if (!Guid.TryParse(principal?.FindFirstValue(SessionClaims.SessionId), out var sessionId)
            || !Guid.TryParse(principal?.FindFirstValue(Microsoft.IdentityModel.JsonWebTokens.JwtRegisteredClaimNames.Sub), out var userId))
        {
            context.Fail("session_missing");
            return;
        }

        var services = context.HttpContext.RequestServices;
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow();
        await using var db = services.GetRequiredService<IPlatformDb>().Create();
        var session = await db.UserSessions.AsNoTracking()
            .Where(s => s.Id == sessionId && s.UserId == userId)
            .Select(s => new { s.RevokedAt, s.ExpiresAt, s.LastSeenAt })
            .SingleOrDefaultAsync(context.HttpContext.RequestAborted);
        if (session is null || session.RevokedAt is not null || session.ExpiresAt <= now)
        {
            context.Fail("session_revoked");
            return;
        }

        if (now - session.LastSeenAt >= LastSeenEvery)
        {
            await db.UserSessions.Where(s => s.Id == sessionId)
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.LastSeenAt, now), context.HttpContext.RequestAborted);
        }
    }

    private static Guid? CurrentSession(HttpContext http) =>
        Guid.TryParse(http.User.FindFirstValue(SessionClaims.SessionId), out var id) ? id : null;

    private static async Task<NoContent> SignOut(HttpContext http, ITenantContext tenant, IPlatformDb platformDb, TimeProvider time, CancellationToken cancellationToken)
    {
        var current = CurrentSession(http);
        await RevokeWhereAsync(platformDb, tenant.UserId!.Value, s => s.Id == current, time.GetUtcNow(), cancellationToken);
        return TypedResults.NoContent();
    }

    private static async Task<Ok<List<SessionResponse>>> List(HttpContext http, ITenantContext tenant, IPlatformDb platformDb, TimeProvider time, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var current = CurrentSession(http);
        await using var db = platformDb.Create();
        var sessions = await db.UserSessions.AsNoTracking()
            .Where(s => s.UserId == tenant.UserId && s.RevokedAt == null && s.ExpiresAt > now)
            .OrderByDescending(s => s.LastSeenAt)
            .ToListAsync(cancellationToken);
        return TypedResults.Ok(sessions.Select(s => new SessionResponse(s.Id, s.Device, s.CreatedAt, s.LastSeenAt, s.Id == current)).ToList());
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> Revoke(
        Guid id, ITenantContext tenant, IPlatformDb platformDb, TimeProvider time, CancellationToken cancellationToken)
    {
        // Someone else's session answers 404, like one that doesn't exist.
        var revoked = await RevokeWhereAsync(platformDb, tenant.UserId!.Value, s => s.Id == id, time.GetUtcNow(), cancellationToken);
        return revoked == 0 ? Problems.NotFound() : TypedResults.NoContent();
    }

    private static async Task<NoContent> RevokeOthers(HttpContext http, ITenantContext tenant, IPlatformDb platformDb, TimeProvider time, CancellationToken cancellationToken)
    {
        var current = CurrentSession(http);
        await RevokeWhereAsync(platformDb, tenant.UserId!.Value, s => s.Id != current, time.GetUtcNow(), cancellationToken);
        return TypedResults.NoContent();
    }

    /// <summary>A lost phone: ends every session of the user. Written to the audit log.</summary>
    private static async Task<Results<NoContent, ProblemHttpResult>> AdminRevokeAll(
        Guid userId, IPlatformDb platformDb, AuditLog audit, TimeProvider time, CancellationToken cancellationToken)
    {
        await using var db = platformDb.Create();
        if (!await db.Users.AnyAsync(u => u.Id == userId, cancellationToken))
        {
            return Problems.NotFound();
        }

        var count = await RevokeWhereAsync(platformDb, userId, _ => true, time.GetUtcNow(), cancellationToken);
        audit.Record(db, "admin.user_sessions_revoked", "user", userId.ToString(), after: new { Sessions = count }, agencyId: Guid.Empty, byPlatformAdmin: true);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.NoContent();
    }

    /// <summary>Ends every session of the user (a password reset).</summary>
    public static Task<int> RevokeAllAsync(IPlatformDb platformDb, Guid userId, DateTimeOffset now, CancellationToken cancellationToken) =>
        RevokeWhereAsync(platformDb, userId, _ => true, now, cancellationToken);

    private static async Task<int> RevokeWhereAsync(
        IPlatformDb platformDb, Guid userId, System.Linq.Expressions.Expression<Func<UserSession, bool>> which, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var db = platformDb.Create();
        return await db.UserSessions
            .Where(s => s.UserId == userId && s.RevokedAt == null)
            .Where(which)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.RevokedAt, now), cancellationToken);
    }
}
