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
using Microsoft.Extensions.Options;

namespace BaytReel.Core.Features.Auth;

public sealed record RequestOtpRequest(string? Email, string? Language);

public sealed record RequestOtpResponse(string Email, int ResendAfterSeconds, int ExpiresInSeconds);

public sealed record VerifyOtpRequest(string? Email, string? Code);

public sealed record VerifyOtpResponse(string AccessToken, DateTimeOffset ExpiresAt, MeResponse Me);

public sealed record MeResponse(Guid Id, string? Email, string? Name, string Language, bool IsPlatformAdmin, IReadOnlyList<MyAgency> Agencies)
{
    /// <summary>The admin's open support views (one per agency), listed in the web app's side menu.</summary>
    public IReadOnlyList<ImpersonationResponse> Impersonations { get; init; } = [];

    /// <summary>False until the account has a password (a platform admin who signs in with a code sets one without a current one).</summary>
    public bool HasPassword { get; init; }
}

public sealed record MyAgency(Guid Id, string Name, string Slug, MemberRole Role);

public static class AuthErrorCodes
{
    public const string OtpTooSoon = "otp_too_soon";
    public const string OtpTooMany = "otp_too_many";
    public const string OtpDeliveryFailed = "otp_delivery_failed";
    public const string OtpInvalid = "otp_invalid";
    public const string OtpExpired = "otp_expired";
    public const string OtpAttemptsExceeded = "otp_attempts_exceeded";
}

/// <summary>
/// Sign-in for platform staff with a code sent by email (agency users sign in with a password, see
/// <see cref="PasswordEndpoints"/>). Only platform admins and the staging demo get a code; any other address gets
/// the same answers and limits, but no email, so the form reveals nothing. Sign-in is platform work (it spans
/// agencies), so it uses the platform role.
/// </summary>
public static class AuthEndpoints
{
    /// <summary>Per-IP limit on everything under /api/auth (codes, password sign-in, sign-up).</summary>
    public const string OtpRateLimitPolicy = "otp";

    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var auth = app.MapGroup("/api/auth").WithTags("Auth").RequireRateLimiting(OtpRateLimitPolicy);
        auth.MapPost("/otp/request", RequestOtp).WithName("RequestOtp");
        auth.MapPost("/otp/verify", VerifyOtp).WithName("VerifyOtp");

        app.MapPasswordEndpoints(auth);
        app.MapGet("/api/me", GetMe).WithTags("Auth").RequireAuthorization().WithName("GetMe");
        app.MapSessionEndpoints();
        return app;
    }

    private static async Task<Results<Accepted<RequestOtpResponse>, ValidationProblem, ProblemHttpResult>> RequestOtp(
        RequestOtpRequest request,
        OtpService otp,
        IPlatformDb platformDb,
        AdminAccess admin,
        IOptions<OtpOptions> otpOptions,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        if (!EmailAddress.TryNormalize(request.Email, out var email))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["email"] = [string.IsNullOrWhiteSpace(request.Email) ? ValidationCodes.Required : ValidationCodes.InvalidEmail],
            });
        }

        bool hasAccount;
        // Codes are only for platform admins (and the demo); agency users sign in with their password.
        hasAccount = admin.IsAdmin(email);

        OtpRequestResult result;
        try
        {
            result = await otp.RequestAsync(email, Languages.OrDefault(request.Language), deliver: hasAccount, cancellationToken);
        }
        catch (OtpDeliveryException)
        {
            return Problems.WithCode(StatusCodes.Status502BadGateway, AuthErrorCodes.OtpDeliveryFailed, "The code could not be sent. Try again.");
        }

        if (result.Outcome != OtpRequestOutcome.Sent)
        {
            http.Response.Headers.RetryAfter = ((int)Math.Ceiling(result.RetryAfter.TotalSeconds)).ToString();
            return result.Outcome == OtpRequestOutcome.TooSoon
                ? Problems.WithCode(StatusCodes.Status429TooManyRequests, AuthErrorCodes.OtpTooSoon, "Wait before requesting another code.")
                : Problems.WithCode(StatusCodes.Status429TooManyRequests, AuthErrorCodes.OtpTooMany, "Too many codes requested. Try again later.");
        }

        return TypedResults.Accepted(
            (string?)null,
            new RequestOtpResponse(email, (int)result.RetryAfter.TotalSeconds, (int)otpOptions.Value.CodeLifetime.TotalSeconds));
    }

    private static async Task<Results<Ok<VerifyOtpResponse>, ValidationProblem, ProblemHttpResult>> VerifyOtp(
        VerifyOtpRequest request,
        OtpService otp,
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
        if (!EmailAddress.TryNormalize(request.Email, out var email))
        {
            errors["email"] = [ValidationCodes.InvalidEmail];
        }

        var code = request.Code?.Trim() ?? "";
        if (code.Length != 6 || !code.All(char.IsAsciiDigit))
        {
            errors["code"] = [ValidationCodes.InvalidCode];
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }

        switch (await otp.VerifyAsync(email, code, cancellationToken))
        {
            case OtpVerifyOutcome.Expired:
                return Problems.WithCode(StatusCodes.Status400BadRequest, AuthErrorCodes.OtpExpired, "The code has expired. Request a new one.");
            case OtpVerifyOutcome.TooManyAttempts:
                return Problems.WithCode(StatusCodes.Status400BadRequest, AuthErrorCodes.OtpAttemptsExceeded, "Too many wrong attempts. Request a new code.");
            case OtpVerifyOutcome.Invalid:
                return Problems.WithCode(StatusCodes.Status400BadRequest, AuthErrorCodes.OtpInvalid, "The code is not correct.");
        }

        await using var db = platformDb.Create();
        // Platform admins get an account on their first sign-in, and so does the demo before its agency exists.
        // Nobody else signs in with a code (none was ever sent to them).
        var user = admin.IsAdmin(email) || demo.IsDemo(email)
            ? await UserDirectory.FindOrCreateAsync(db, email, time, cancellationToken)
            : null;
        if (user is null)
        {
            return Problems.WithCode(StatusCodes.Status400BadRequest, AuthErrorCodes.OtpInvalid, "The code is not correct.");
        }

        return TypedResults.Ok(await StartSessionAsync(db, user, tokens, admin, audit, time, http, cancellationToken));
    }

    /// <summary>Signs the user in on this device: a new session (audited when the device is new) and its token.</summary>
    internal static async Task<VerifyOtpResponse> StartSessionAsync(
        CoreDbContext db, User user, TokenService tokens, AdminAccess admin, AuditLog audit, TimeProvider time, HttpContext http, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        user.LastSignInAt = now;

        var session = new UserSession
        {
            Id = Guid.CreateVersion7(now),
            UserId = user.Id,
            Device = DeviceLabel.From(http.Request.Headers.UserAgent.ToString()),
            CreatedAt = now,
            LastSeenAt = now,
            ExpiresAt = now + tokens.Lifetime,
        };
        var known = await db.UserSessions.Where(s => s.UserId == user.Id).Select(s => s.Device).Distinct().ToListAsync(cancellationToken);
        if (known.Count > 0 && !known.Contains(session.Device))
        {
            // Not an agency action: recorded without an agency, readable by platform admins.
            audit.Record(db, "auth.new_device_sign_in", "user", user.Id.ToString(), after: new { session.Device }, agencyId: Guid.Empty);
        }

        db.UserSessions.Add(session);
        await db.SaveChangesAsync(cancellationToken);

        var token = tokens.CreateFor(user.Id, session.Id, session.ExpiresAt);
        return new VerifyOtpResponse(token.Token, token.ExpiresAt, await LoadMeAsync(db, user, admin, now, cancellationToken));
    }

    private static async Task<Results<Ok<MeResponse>, ProblemHttpResult>> GetMe(
        ITenantContext tenant, IPlatformDb platformDb, AdminAccess admin, TimeProvider time, CancellationToken cancellationToken)
    {
        await using var db = platformDb.Create();
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == tenant.UserId, cancellationToken);
        return user is null ? Problems.NotFound() : TypedResults.Ok(await LoadMeAsync(db, user, admin, time.GetUtcNow(), cancellationToken));
    }

    private static async Task<MeResponse> LoadMeAsync(CoreDbContext db, User user, AdminAccess admin, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var agencies = await (
                from m in db.Memberships
                join a in db.Agencies on m.AgencyId equals a.Id
                where m.UserId == user.Id && a.Status == Agencies.AgencyStatus.Active
                orderby a.Name
                select new MyAgency(a.Id, a.Name, a.Slug, m.Role))
            .ToListAsync(cancellationToken);
        var isAdmin = admin.IsAdmin(user.Email, user.PhoneNumber);
        return new MeResponse(user.Id, user.Email, user.Name, user.Language, isAdmin, agencies)
        {
            Impersonations = isAdmin ? await ImpersonationAccess.ListForAsync(db, user.Id, now, cancellationToken) : [],
            HasPassword = user.PasswordHash is not null,
        };
    }
}
