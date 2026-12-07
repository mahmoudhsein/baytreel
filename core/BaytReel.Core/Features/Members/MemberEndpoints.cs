using BaytReel.Core.Audit;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Features.Admin;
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

/// <summary>Everyone added is staff: agencies have one role (see <see cref="MemberRole"/>).</summary>
public sealed record AddMemberRequest(string? Email, string? DisplayName);

public sealed record UpdateMemberRequest(string? DisplayName);

/// <param name="MaxUsers">How many users the agency may have; null means no limit.</param>
public sealed record AgencyUsersResponse(int? MaxUsers, List<MemberResponse> Users);

public sealed record SetUserLimitRequest(int? MaxUsers);

public static class MemberErrorCodes
{
    public const string AlreadyMember = "already_member";

    /// <summary>An agency keeps at least one user.</summary>
    public const string LastMember = "last_member";

    /// <summary>The agency already has as many users as its limit allows.</summary>
    public const string UserLimitReached = "user_limit_reached";

    /// <summary>The new limit is below the agency's current number of users; remove users first.</summary>
    public const string UserLimitBelowUsers = "user_limit_below_users";
}

/// <summary>
/// An agency's users (architecture §4.2). Only the platform admin adds, renames and removes them, by sign-in email;
/// agencies have no team page. All users of an agency are equal (staff). BaytReel sends no invitation email: the admin
/// tells the person, who signs in with a code sent to that address. The admin can cap how many users an agency has
/// (<see cref="Agencies.Agency.MaxUsers"/>): past it nobody more can be added, so nobody more gets in. Every change is
/// in the agency's audit log.
/// </summary>
public static class MemberEndpoints
{
    public const int MaxNameLength = 120;

    public const int MaxUserLimit = 1000;

    public static IEndpointRouteBuilder MapMemberEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/admin/agencies/{agencyId:guid}/users").WithTags("Admin").RequirePlatformAdmin();
        group.MapGet("", ListMembers).WithName("AdminListAgencyUsers");
        group.MapPost("", AddMember).WithName("AdminAddAgencyUser");
        group.MapPut("/{id:guid}", UpdateMember).WithName("AdminUpdateAgencyUser");
        group.MapDelete("/{id:guid}", RemoveMember).WithName("AdminRemoveAgencyUser");
        group.MapPut("/limit", SetLimit).WithName("AdminSetAgencyUserLimit");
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

    private static async Task<Results<Created<MemberResponse>, ValidationProblem, ProblemHttpResult>> AddMember(
        Guid agencyId,
        AddMemberRequest request,
        IPlatformDb platformDb,
        AuditLog audit,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        if (!EmailAddress.TryNormalize(request.Email, out var email))
        {
            errors["email"] = [string.IsNullOrWhiteSpace(request.Email) ? ValidationCodes.Required : ValidationCodes.InvalidEmail];
        }

        var name = request.DisplayName?.Trim();
        if (name?.Length > MaxNameLength)
        {
            errors["displayName"] = [ValidationCodes.TooLong];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        await using var db = platformDb.Create();
        var agency = await db.Agencies.AsNoTracking().SingleOrDefaultAsync(a => a.Id == agencyId, cancellationToken);
        if (agency is null)
        {
            return Problems.NotFound();
        }

        if (agency.MaxUsers is { } limit && await db.Memberships.CountAsync(m => m.AgencyId == agencyId, cancellationToken) >= limit)
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, MemberErrorCodes.UserLimitReached,
                "This agency already has as many users as its limit allows.");
        }

        var user = await UserDirectory.FindOrCreateAsync(db, email, time, cancellationToken);
        if (await db.Memberships.AnyAsync(m => m.AgencyId == agencyId && m.UserId == user.Id, cancellationToken))
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, MemberErrorCodes.AlreadyMember, "This person is already a user of this agency.");
        }

        var membership = new Membership
        {
            Id = Guid.CreateVersion7(time.GetUtcNow()),
            AgencyId = agencyId,
            UserId = user.Id,
            Role = MemberRole.Staff,
            DisplayName = string.IsNullOrEmpty(name) ? null : name,
            CreatedAt = time.GetUtcNow(),
        };
        db.Memberships.Add(membership);
        audit.Record(db, "member.added", "membership", membership.Id.ToString(),
            after: new { membership.UserId, membership.DisplayName }, agencyId: agencyId, byPlatformAdmin: true);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, MemberErrorCodes.AlreadyMember, "This person is already a user of this agency.");
        }

        return TypedResults.Created(
            $"/api/admin/agencies/{agencyId}/users/{membership.Id}",
            new MemberResponse(membership.Id, user.Id, user.Email, membership.DisplayName, membership.Role, membership.CreatedAt));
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

        if (!await db.Memberships.AnyAsync(m => m.AgencyId == agencyId && m.Id != id, cancellationToken))
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, MemberErrorCodes.LastMember, "An agency needs at least one user.");
        }

        db.Memberships.Remove(membership);
        audit.Record(db, "member.removed", "membership", id.ToString(),
            before: new { membership.UserId, membership.DisplayName }, agencyId: agencyId, byPlatformAdmin: true);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.NoContent();
    }
}
