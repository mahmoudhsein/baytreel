using BaytReel.Core.Audit;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Features.Admin;
using BaytReel.Core.Features.Demo;
using BaytReel.Core.Features.Members;
using BaytReel.Core.Tenancy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace BaytReel.Core.Features.Auth;

public sealed record SignInRequest(string? Email, string? Password);

/// <param name="AgencyCode">The code the platform admin gave the agency (<see cref="AgencyCodes"/>).</param>
public sealed record SignUpRequest(string? AgencyCode, string? Email, string? Password, string? Name, string? Language);

/// <param name="CurrentPassword">Not needed while the account has no password yet (a platform admin's first one).</param>
public sealed record ChangePasswordRequest(string? CurrentPassword, string? NewPassword);

public static class PasswordErrorCodes
{
    /// <summary>Wrong email or password; the answer never says which.</summary>
    public const string InvalidCredentials = "invalid_credentials";

    /// <summary>Too many wrong passwords in a row: password sign-in waits (Retry-After).</summary>
    public const string SignInLocked = "sign_in_locked";

    public const string AgencyCodeInvalid = "agency_code_invalid";

    /// <summary>The email already has an account whose password wasn't given (or has none yet): sign in, or ask the
    /// platform admin to reset the password.</summary>
    public const string EmailTaken = "email_taken";
}

/// <summary>
/// Email and password sign-in for agency users (architecture §4.2). People create their own account with the code
/// the platform admin gave their agency; they join it as staff unless it has reached its user limit. There is no
/// email reset: the platform admin gives a temporary password (<see cref="Members.MemberEndpoints"/>). Every
/// endpoint here is under the per-IP auth limit, and an account locks for a while after too many wrong passwords.
/// </summary>
public static class PasswordEndpoints
{
    public static IEndpointRouteBuilder MapPasswordEndpoints(this IEndpointRouteBuilder app, RouteGroupBuilder auth)
    {
        auth.MapPost("/sign-in", SignIn).WithName("SignIn");
        auth.MapPost("/sign-up", SignUp).WithName("SignUp");
        app.MapPut("/api/me/password", ChangePassword).WithTags("Auth").RequireAuthorization().WithName("ChangePassword");
        return app;
    }

    private static async Task<Results<Ok<VerifyOtpResponse>, ValidationProblem, ProblemHttpResult>> SignIn(
        SignInRequest request,
        PasswordHasher passwords,
        TokenService tokens,
        IPlatformDb platformDb,
        AdminAccess admin,
        AuditLog audit,
        DemoAccount demo,
        TimeProvider time,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        if (!EmailAddress.TryNormalize(request.Email, out var email) || string.IsNullOrEmpty(request.Password))
        {
            var errors = new Dictionary<string, string[]>();
            if (!EmailAddress.TryNormalize(request.Email, out _))
            {
                errors["email"] = [string.IsNullOrWhiteSpace(request.Email) ? ValidationCodes.Required : ValidationCodes.InvalidEmail];
            }

            if (string.IsNullOrEmpty(request.Password))
            {
                errors["password"] = [ValidationCodes.Required];
            }

            return TypedResults.ValidationProblem(errors);
        }

        var password = request.Password!;
        await using var db = platformDb.Create();
        var now = time.GetUtcNow();

        // The staging demo signs in with its fixed code as the password (nothing is stored for it).
        if (demo.Matches(email, password))
        {
            var demoUser = await UserDirectory.FindOrCreateAsync(db, email, time, cancellationToken);
            return TypedResults.Ok(await AuthEndpoints.StartSessionAsync(db, demoUser, tokens, admin, audit, time, http, cancellationToken));
        }

        var user = password.Length > PasswordHasher.MaxLength ? null : await db.Users.SingleOrDefaultAsync(u => u.Email == email, cancellationToken);
        if (user?.LockedUntil > now)
        {
            http.Response.Headers.RetryAfter = ((int)Math.Ceiling((user.LockedUntil.Value - now).TotalSeconds)).ToString();
            return Problems.WithCode(StatusCodes.Status429TooManyRequests, PasswordErrorCodes.SignInLocked, "Too many wrong passwords. Try again later.");
        }

        // An unknown email is checked against a dummy hash, so the answer takes as long and says the same.
        if (!passwords.Verify(user?.PasswordHash, password[..Math.Min(password.Length, PasswordHasher.MaxLength)], out var needsRehash) || user is null)
        {
            if (user?.PasswordHash is not null)
            {
                user.FailedSignIns++;
                if (user.FailedSignIns >= passwords.Options.MaxFailedAttempts)
                {
                    user.FailedSignIns = 0;
                    user.LockedUntil = now + passwords.Options.Lockout;
                    audit.Record(db, "auth.sign_in_locked", "user", user.Id.ToString(), agencyId: Guid.Empty);
                }

                await db.SaveChangesAsync(cancellationToken);
            }

            return Problems.WithCode(StatusCodes.Status400BadRequest, PasswordErrorCodes.InvalidCredentials, "The email or password is not correct.");
        }

        user.FailedSignIns = 0;
        user.LockedUntil = null;
        if (needsRehash)
        {
            user.PasswordHash = passwords.Hash(password);
        }

        return TypedResults.Ok(await AuthEndpoints.StartSessionAsync(db, user, tokens, admin, audit, time, http, cancellationToken));
    }

    private static async Task<Results<Ok<VerifyOtpResponse>, ValidationProblem, ProblemHttpResult>> SignUp(
        SignUpRequest request,
        PasswordHasher passwords,
        TokenService tokens,
        IPlatformDb platformDb,
        AdminAccess admin,
        AuditLog audit,
        DemoAccount demo,
        TimeProvider time,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        var code = AgencyCodes.Normalize(request.AgencyCode);
        if (code.Length == 0)
        {
            errors["agencyCode"] = [ValidationCodes.Required];
        }

        if (!EmailAddress.TryNormalize(request.Email, out var email))
        {
            errors["email"] = [string.IsNullOrWhiteSpace(request.Email) ? ValidationCodes.Required : ValidationCodes.InvalidEmail];
        }

        if (passwords.Problem(request.Password) is { } passwordProblem)
        {
            errors["password"] = [passwordProblem];
        }

        var name = request.Name?.Trim() ?? "";
        if (name.Length == 0)
        {
            errors["name"] = [ValidationCodes.Required];
        }
        else if (name.Length > MemberEndpoints.MaxNameLength)
        {
            errors["name"] = [ValidationCodes.TooLong];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        await using var db = platformDb.Create();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var agency = code.Length > AgencyCodes.MaxLength ? null : await db.Agencies
            .FromSqlInterpolated($"SELECT * FROM core.agencies WHERE sign_up_code = {code} AND status = 'Active' FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);
        if (agency is null)
        {
            return Problems.WithCode(StatusCodes.Status400BadRequest, PasswordErrorCodes.AgencyCodeInvalid, "This agency code is not correct.");
        }

        // Nobody can create an account for a platform admin's or the demo's email: those come from configuration,
        // and an agency code proves nothing about who owns an address.
        var user = await db.Users.SingleOrDefaultAsync(u => u.Email == email, cancellationToken);
        if (admin.IsAdmin(email) || demo.IsDemo(email) || (user is not null && !passwords.Verify(user.PasswordHash, request.Password!, out _)))
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, PasswordErrorCodes.EmailTaken,
                "This email already has an account. Sign in with its password, or ask BaytReel to reset it.");
        }

        if (user is not null)
        {
            var agencyIds = await db.Memberships.Where(m => m.UserId == user.Id).Select(m => m.AgencyId).ToListAsync(cancellationToken);
            if (agencyIds.Contains(agency.Id))
            {
                return Problems.WithCode(StatusCodes.Status409Conflict, MemberErrorCodes.AlreadyMember, "You already belong to this agency. Sign in instead.");
            }

            // Everyone belongs to exactly one agency; a second code never adds another.
            if (agencyIds.Count > 0)
            {
                return Problems.WithCode(StatusCodes.Status409Conflict, MemberErrorCodes.BelongsToAnotherAgency,
                    "This account already belongs to another agency.");
            }
        }

        // The agency row is locked, so two sign-ups at once can't both take the last place.
        if (agency.MaxUsers is { } limit && await db.Memberships.CountAsync(m => m.AgencyId == agency.Id, cancellationToken) >= limit)
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, MemberErrorCodes.UserLimitReached,
                "This agency has reached its user limit. Ask BaytReel for more places.");
        }

        var now = time.GetUtcNow();
        if (user is null)
        {
            user = new User
            {
                Id = Guid.CreateVersion7(now),
                Email = email,
                Name = name,
                Language = Languages.OrDefault(request.Language),
                PasswordHash = passwords.Hash(request.Password!),
                CreatedAt = now,
            };
            db.Users.Add(user);
        }

        var membership = new Membership
        {
            Id = Guid.CreateVersion7(now),
            AgencyId = agency.Id,
            UserId = user.Id,
            Role = MemberRole.Staff,
            DisplayName = name,
            CreatedAt = now,
        };
        db.Memberships.Add(membership);
        audit.Record(db, "member.signed_up", "membership", membership.Id.ToString(), after: new { membership.UserId, membership.DisplayName },
            agencyId: agency.Id);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            return Problems.WithCode(StatusCodes.Status409Conflict, PasswordErrorCodes.EmailTaken, "This email already has an account.");
        }

        var response = await AuthEndpoints.StartSessionAsync(db, user, tokens, admin, audit, time, http, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return TypedResults.Ok(response);
    }

    private static async Task<Results<NoContent, ValidationProblem, ProblemHttpResult>> ChangePassword(
        ChangePasswordRequest request, ITenantContext tenant, PasswordHasher passwords, IPlatformDb platformDb, AuditLog audit, CancellationToken cancellationToken)
    {
        if (passwords.Problem(request.NewPassword) is { } problem)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["newPassword"] = [problem] });
        }

        await using var db = platformDb.Create();
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == tenant.UserId, cancellationToken);
        if (user is null)
        {
            return Problems.NotFound();
        }

        if (user.PasswordHash is not null && !passwords.Verify(user.PasswordHash, request.CurrentPassword ?? "", out _))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["currentPassword"] = [ValidationCodes.NotAllowed] });
        }

        user.PasswordHash = passwords.Hash(request.NewPassword!);
        user.FailedSignIns = 0;
        user.LockedUntil = null;
        audit.Record(db, "auth.password_changed", "user", user.Id.ToString(), agencyId: Guid.Empty);
        await db.SaveChangesAsync(cancellationToken);
        return TypedResults.NoContent();
    }
}
