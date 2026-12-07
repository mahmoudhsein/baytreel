using BaytReel.Core.Audit;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Core.Features.Members;

/// <param name="Email">The member's sign-in email; null for someone added before sign-in moved to email, who
/// can't sign in until a platform admin gives them one.</param>
public sealed record MemberResponse(Guid Id, Guid UserId, string? Email, string? DisplayName, MemberRole Role, DateTimeOffset CreatedAt);

public sealed record AddMemberRequest(string? Email, string? DisplayName, MemberRole? Role);

public sealed record UpdateMemberRequest(string? DisplayName, MemberRole? Role);

public static class MemberErrorCodes
{
    public const string AlreadyMember = "already_member";
    public const string LastOwner = "last_owner";
}

/// <summary>Members of the current agency. Owners add and remove members by sign-in email; BaytReel sends no invitation
/// email, the owner tells the person (they sign in with a code sent to that address).</summary>
public static class MemberEndpoints
{
    public static IEndpointRouteBuilder MapMemberEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/agency/members").WithTags("Members");
        group.MapGet("", ListMembers).RequireAgency(MemberRole.Manager).WithName("ListMembers");
        group.MapPost("", AddMember).RequireAgency(MemberRole.Owner).WithName("AddMember");
        group.MapPut("/{id:guid}", UpdateMember).RequireAgency(MemberRole.Owner).WithName("UpdateMember");
        group.MapDelete("/{id:guid}", RemoveMember).RequireAgency(MemberRole.Owner).WithName("RemoveMember");
        return app;
    }

    private static async Task<Ok<List<MemberResponse>>> ListMembers(CoreDbContext db, CancellationToken cancellationToken)
    {
        var members = await db.Memberships.AsNoTracking()
            .OrderBy(m => m.Role).ThenBy(m => m.DisplayName)
            .Select(m => new MemberResponse(m.Id, m.UserId, m.User!.Email, m.DisplayName, m.Role, m.CreatedAt))
            .ToListAsync(cancellationToken);
        return TypedResults.Ok(members);
    }

    private static async Task<Results<Created<MemberResponse>, ValidationProblem, ProblemHttpResult>> AddMember(
        AddMemberRequest request,
        CoreDbContext db,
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

        if (request.Role is null)
        {
            errors["role"] = [ValidationCodes.Required];
        }

        var name = request.DisplayName?.Trim();
        if (name?.Length > 120)
        {
            errors["displayName"] = [ValidationCodes.TooLong];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        User user;
        await using (var platform = platformDb.Create())
        {
            user = await UserDirectory.FindOrCreateAsync(platform, email, time, cancellationToken);
        }

        if (await db.Memberships.AnyAsync(m => m.UserId == user.Id, cancellationToken))
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, MemberErrorCodes.AlreadyMember, "This person is already a member.");
        }

        var membership = new Membership
        {
            Id = Guid.CreateVersion7(time.GetUtcNow()),
            UserId = user.Id,
            Role = request.Role!.Value,
            DisplayName = string.IsNullOrEmpty(name) ? null : name,
            CreatedAt = time.GetUtcNow(),
        };
        db.Memberships.Add(membership);
        audit.Record(db, "member.added", "membership", membership.Id.ToString(), after: new { membership.UserId, membership.Role, membership.DisplayName });
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, MemberErrorCodes.AlreadyMember, "This person is already a member.");
        }

        return TypedResults.Created(
            $"/api/agency/members/{membership.Id}",
            new MemberResponse(membership.Id, user.Id, user.Email, membership.DisplayName, membership.Role, membership.CreatedAt));
    }

    private static async Task<Results<Ok<MemberResponse>, ValidationProblem, ProblemHttpResult>> UpdateMember(
        Guid id, UpdateMemberRequest request, CoreDbContext db, AuditLog audit, CancellationToken cancellationToken)
    {
        var membership = await db.Memberships.Include(m => m.User).SingleOrDefaultAsync(m => m.Id == id, cancellationToken);
        if (membership is null)
        {
            return Problems.NotFound();
        }

        var name = request.DisplayName?.Trim();
        if (name?.Length > 120)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["displayName"] = [ValidationCodes.TooLong] });
        }

        var before = new { membership.Role, membership.DisplayName };
        var role = request.Role ?? membership.Role;
        if (membership.Role == MemberRole.Owner && role != MemberRole.Owner && !await HasAnotherOwnerAsync(db, id, cancellationToken))
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, MemberErrorCodes.LastOwner, "An agency needs at least one owner.");
        }

        membership.Role = role;
        membership.DisplayName = string.IsNullOrEmpty(name) ? null : name;
        audit.Record(db, "member.updated", "membership", id.ToString(), before, new { membership.Role, membership.DisplayName });
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.Ok(new MemberResponse(membership.Id, membership.UserId, membership.User!.Email, membership.DisplayName, membership.Role, membership.CreatedAt));
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> RemoveMember(
        Guid id, CoreDbContext db, AuditLog audit, CancellationToken cancellationToken)
    {
        var membership = await db.Memberships.SingleOrDefaultAsync(m => m.Id == id, cancellationToken);
        if (membership is null)
        {
            return Problems.NotFound();
        }

        if (membership.Role == MemberRole.Owner && !await HasAnotherOwnerAsync(db, id, cancellationToken))
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, MemberErrorCodes.LastOwner, "An agency needs at least one owner.");
        }

        db.Memberships.Remove(membership);
        audit.Record(db, "member.removed", "membership", id.ToString(), before: new { membership.UserId, membership.Role, membership.DisplayName });
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.NoContent();
    }

    private static Task<bool> HasAnotherOwnerAsync(CoreDbContext db, Guid exceptMembershipId, CancellationToken cancellationToken) =>
        db.Memberships.AnyAsync(m => m.Role == MemberRole.Owner && m.Id != exceptMembershipId, cancellationToken);
}
