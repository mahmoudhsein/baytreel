using BaytReel.Core.Audit;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Tenancy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Core.Features.Admin;

public sealed record AdminUserAgency(Guid Id, string Name, MemberRole Role);

/// <summary>Someone added before sign-in moved to email: shown by the number they used to sign in with.</summary>
public sealed record AdminUserWithoutEmailResponse(
    Guid Id, string? PhoneNumber, string? Name, DateTimeOffset CreatedAt, DateTimeOffset? LastSignInAt, IReadOnlyList<AdminUserAgency> Agencies);

public sealed record SetUserEmailRequest(string? Email);

public sealed record AdminUserResponse(Guid Id, string? Email, string? Name);

public static class AdminUserErrorCodes
{
    /// <summary>Another account signs in with this email.</summary>
    public const string EmailTaken = "email_taken";

    /// <summary>The account already has a sign-in email; changing one is not offered.</summary>
    public const string EmailAlreadySet = "email_already_set";
}

/// <summary>
/// Moving people over from phone sign-in (architecture §4.2): a platform admin gives each account that has no
/// sign-in email one, so it keeps its memberships, roles and history. Only accounts without an email can be given
/// one; nobody can change an existing sign-in email here.
/// </summary>
public static class AdminUserEndpoints
{
    public static IEndpointRouteBuilder MapAdminUserEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/admin/users").WithTags("Admin").RequirePlatformAdmin();
        group.MapGet("/without-email", ListWithoutEmail).WithName("AdminListUsersWithoutEmail");
        group.MapPut("/{id:guid}/email", SetEmail).WithName("AdminSetUserEmail");
        return app;
    }

    private static async Task<Ok<List<AdminUserWithoutEmailResponse>>> ListWithoutEmail(IPlatformDb platformDb, CancellationToken cancellationToken)
    {
        await using var db = platformDb.Create();
        var users = await db.Users.AsNoTracking().Where(u => u.Email == null)
            .OrderByDescending(u => u.LastSignInAt).ThenBy(u => u.CreatedAt)
            .ToListAsync(cancellationToken);
        var ids = users.Select(u => u.Id).ToList();
        var agencies = (await (
                from m in db.Memberships.AsNoTracking()
                join a in db.Agencies.AsNoTracking() on m.AgencyId equals a.Id
                where ids.Contains(m.UserId)
                orderby a.Name
                select new { m.UserId, Agency = new AdminUserAgency(a.Id, a.Name, m.Role) })
            .ToListAsync(cancellationToken))
            .ToLookup(x => x.UserId, x => x.Agency);
        return TypedResults.Ok(users
            .Select(u => new AdminUserWithoutEmailResponse(u.Id, u.PhoneNumber, u.Name, u.CreatedAt, u.LastSignInAt, agencies[u.Id].ToList()))
            .ToList());
    }

    private static async Task<Results<Ok<AdminUserResponse>, ValidationProblem, ProblemHttpResult>> SetEmail(
        Guid id, SetUserEmailRequest request, IPlatformDb platformDb, AuditLog audit, CancellationToken cancellationToken)
    {
        if (!EmailAddress.TryNormalize(request.Email, out var email))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["email"] = [string.IsNullOrWhiteSpace(request.Email) ? ValidationCodes.Required : ValidationCodes.InvalidEmail],
            });
        }

        await using var db = platformDb.Create();
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == id, cancellationToken);
        if (user is null)
        {
            return Problems.NotFound();
        }

        if (user.Email is not null)
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, AdminUserErrorCodes.EmailAlreadySet, "This person already signs in with an email.");
        }

        if (await db.Users.AnyAsync(u => u.Email == email, cancellationToken))
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, AdminUserErrorCodes.EmailTaken, "Another account signs in with this email.");
        }

        user.Email = email;
        var agencyIds = await db.Memberships.Where(m => m.UserId == id).Select(m => m.AgencyId).ToListAsync(cancellationToken);
        // In each of the person's agencies' logs (or the platform's, without one), without the address itself.
        foreach (var agencyId in agencyIds.DefaultIfEmpty(Guid.Empty))
        {
            audit.Record(db, "admin.user_email_set", "user", id.ToString(), agencyId: agencyId, byPlatformAdmin: true);
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, AdminUserErrorCodes.EmailTaken, "Another account signs in with this email.");
        }

        return TypedResults.Ok(new AdminUserResponse(user.Id, user.Email, user.Name));
    }
}
