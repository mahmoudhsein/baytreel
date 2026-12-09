using BaytReel.Core.Audit;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Features.Admin;
using BaytReel.Core.Features.Auth;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Core.Features.Members;

/// <param name="Email">The user's sign-in email; null for someone added before sign-in moved to email, who can't sign
/// in until a platform admin gives them one.</param>
public sealed record MemberResponse(Guid Id, Guid UserId, string? Email, string? DisplayName, MemberRole Role, DateTimeOffset CreatedAt);

public sealed record UpdateMemberRequest(string? DisplayName);

/// <param name="MaxUsers">How many users the agency may have; null means no limit.</param>
public sealed record AgencyUsersResponse(int? MaxUsers, List<MemberResponse> Users);

public sealed record SetUserLimitRequest(int? MaxUsers);

/// <summary>Shown to the platform admin once, to pass on; the person changes it after signing in.</summary>
public sealed record TemporaryPasswordResponse(string TemporaryPassword);

public static class MemberErrorCodes
{
    public const string AlreadyMember = "already_member";
    public const string BelongsToAnotherAgency = "belongs_to_another_agency";

    /// <summary>The agency already has as many users as its limit allows.</summary>
    public const string UserLimitReached = "user_limit_reached";

    /// <summary>The new limit is below the agency's current number of users; remove users first.</summary>
    public const string UserLimitBelowUsers = "user_limit_below_users";
}

/// <summary>
/// An agency's users (architecture §4.2), as the platform admin sees them. People join by creating their account with
/// the agency's code (<see cref="Auth.PasswordEndpoints"/>); agencies have no team page. All users are equal (staff).
/// The admin renames and removes users, caps how many an agency may have (<see cref="Agencies.Agency.MaxUsers"/>:
/// past it nobody more can sign up) and gives a temporary password to someone who forgot theirs. Every change is in
/// the agency's audit log.
/// </summary>
public static class MemberEndpoints
{
    public const int MaxNameLength = 120;

    public const int MaxUserLimit = 1000;

    public static IEndpointRouteBuilder MapMemberEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/admin/agencies/{agencyId:guid}/users").WithTags("Admin").RequirePlatformAdmin();
        group.MapGet("", ListMembers).WithName("AdminListAgencyUsers");
        group.MapPut("/{id:guid}", UpdateMember).WithName("AdminUpdateAgencyUser");
        group.MapDelete("/{id:guid}", RemoveMember).WithName("AdminRemoveAgencyUser");
        group.MapPut("/limit", SetLimit).WithName("AdminSetAgencyUserLimit");
        group.MapPost("/{id:guid}/password", ResetPassword).WithName("AdminResetAgencyUserPassword");
        return app;
    }

    private static async Task<Results<Ok<AgencyUsersResponse>, ProblemHttpResult>> ListMembers(
        Guid agencyId, IPlatformDb platformDb, CancellationToken cancellationToken)
    {
        await using var db = platformDb.Create();
        var agency = await db.Agencies.AsNoTracking().SingleOrDefaultAsync(a => a.Id == agencyId, cancellationToken);
        if (agency is null)
        {
            return Problems.NotFound();
        }

        return TypedResults.Ok(new AgencyUsersResponse(agency.MaxUsers, await UsersAsync(db, agencyId, cancellationToken)));
    }

    private static Task<List<MemberResponse>> UsersAsync(CoreDbContext db, Guid agencyId, CancellationToken cancellationToken) =>
        db.Memberships.AsNoTracking().Where(m => m.AgencyId == agencyId)
            .OrderBy(m => m.DisplayName).ThenBy(m => m.CreatedAt)
            .Select(m => new MemberResponse(m.Id, m.UserId, m.User!.Email, m.DisplayName, m.Role, m.CreatedAt))
            .ToListAsync(cancellationToken);

    private static async Task<Results<Ok<AgencyUsersResponse>, ValidationProblem, ProblemHttpResult>> SetLimit(
        Guid agencyId, SetUserLimitRequest request, IPlatformDb platformDb, AuditLog audit, CancellationToken cancellationToken)
    {
        if (request.MaxUsers is < 1 or > MaxUserLimit)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["maxUsers"] = [ValidationCodes.OutOfRange] });
        }

        await using var db = platformDb.Create();
        var agency = await db.Agencies.SingleOrDefaultAsync(a => a.Id == agencyId, cancellationToken);
        if (agency is null)
        {
            return Problems.NotFound();
        }

        var count = await db.Memberships.CountAsync(m => m.AgencyId == agencyId, cancellationToken);
        if (request.MaxUsers < count)
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, MemberErrorCodes.UserLimitBelowUsers,
                "The agency has more users than this limit. Remove users first.");
        }

        var before = new { agency.MaxUsers };
        agency.MaxUsers = request.MaxUsers;
        audit.Record(db, "admin.user_limit_set", "agency", agencyId.ToString(), before, new { agency.MaxUsers },
            agencyId: agencyId, byPlatformAdmin: true);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(new AgencyUsersResponse(agency.MaxUsers, await UsersAsync(db, agencyId, cancellationToken)));
    }

    private static async Task<Results<Ok<MemberResponse>, ValidationProblem, ProblemHttpResult>> UpdateMember(
        Guid agencyId, Guid id, UpdateMemberRequest request, IPlatformDb platformDb, AuditLog audit, CancellationToken cancellationToken)
    {
        await using var db = platformDb.Create();
        var membership = await db.Memberships.Include(m => m.User).SingleOrDefaultAsync(m => m.AgencyId == agencyId && m.Id == id, cancellationToken);
        if (membership is null)
        {
            return Problems.NotFound();
        }

        var name = request.DisplayName?.Trim();
        if (name?.Length > MaxNameLength)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["displayName"] = [ValidationCodes.TooLong] });
        }

        var before = new { membership.DisplayName };
        membership.DisplayName = string.IsNullOrEmpty(name) ? null : name;
        audit.Record(db, "member.updated", "membership", id.ToString(), before, new { membership.DisplayName }, agencyId: agencyId, byPlatformAdmin: true);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(new MemberResponse(membership.Id, membership.UserId, membership.User!.Email, membership.DisplayName, membership.Role, membership.CreatedAt));
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> RemoveMember(
        Guid agencyId, Guid id, IPlatformDb platformDb, AuditLog audit, CancellationToken cancellationToken)
    {
        await using var db = platformDb.Create();
        var membership = await db.Memberships.SingleOrDefaultAsync(m => m.AgencyId == agencyId && m.Id == id, cancellationToken);
        if (membership is null)
        {
            return Problems.NotFound();
        }

        db.Memberships.Remove(membership);
        audit.Record(db, "member.removed", "membership", id.ToString(),
            before: new { membership.UserId, membership.DisplayName }, agencyId: agencyId, byPlatformAdmin: true);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// A forgotten password (there is no email reset): a temporary password for the admin to pass on. Every session of
    /// the person ends, and the lockout is lifted.
    /// </summary>
    private static async Task<Results<Ok<TemporaryPasswordResponse>, ProblemHttpResult>> ResetPassword(
        Guid agencyId, Guid id, IPlatformDb platformDb, PasswordHasher passwords, AuditLog audit, TimeProvider time, CancellationToken cancellationToken)
    {
        await using var db = platformDb.Create();
        var membership = await db.Memberships.Include(m => m.User).SingleOrDefaultAsync(m => m.AgencyId == agencyId && m.Id == id, cancellationToken);
        if (membership?.User is not { } user)
        {
            return Problems.NotFound();
        }

        var temporary = PasswordHasher.Temporary();
        user.PasswordHash = passwords.Hash(temporary);
        user.FailedSignIns = 0;
        user.LockedUntil = null;
        audit.Record(db, "admin.password_reset", "membership", id.ToString(), after: new { membership.UserId }, agencyId: agencyId, byPlatformAdmin: true);
        await db.SaveChangesAsync(cancellationToken);
        await SessionEndpoints.RevokeAllAsync(platformDb, user.Id, time.GetUtcNow(), cancellationToken);
        return TypedResults.Ok(new TemporaryPasswordResponse(temporary));
    }
}
