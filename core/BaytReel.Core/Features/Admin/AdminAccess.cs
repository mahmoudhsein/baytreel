using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Tenancy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BaytReel.Core.Features.Admin;

public sealed class AdminOptions
{
    public const string SectionName = "Admin";

    /// <summary>Sign-in emails of BaytReel staff who may open the platform admin pages.</summary>
    public string[] Emails { get; set; } = [];

    /// <summary>
    /// A first password for admins who have none yet, so they can sign in with email and password without any
    /// email service. Applied at API start; never replaces an existing password. Remove it after the first sign-in.
    /// </summary>
    public string? BootstrapPassword { get; set; }

    /// <summary>
    /// Transition from phone sign-in only (architecture §4.2): the numbers admins signed in with before. They
    /// count only for an account that has no email yet, so an admin's open session keeps /admin until they give
    /// their account an email; nobody can sign in by phone any more. Remove once every admin has moved.
    /// </summary>
    public string[] PhoneNumbers { get; set; } = [];
}

public sealed class AdminAccess(IOptions<AdminOptions> options, IOptions<PhoneOptions> phoneOptions, ILogger<AdminAccess> logger)
{
    private readonly Lazy<HashSet<string>> _phones = new(() =>
    {
        var numbers = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in options.Value.PhoneNumbers)
        {
            if (PhoneNumberNormalizer.TryNormalize(entry, phoneOptions.Value.DefaultRegion, out var e164))
            {
                numbers.Add(e164);
            }
        }

        return numbers;
    });

    // Settings are typed by hand ("Mahmoud@BaytReel.com "), so they are normalized like a sign-in
    // email; an entry that isn't an email address is skipped and logged without its value.
    private readonly Lazy<HashSet<string>> _emails = new(() =>
    {
        var emails = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (entry, index) in options.Value.Emails.Select((e, i) => (e, i)))
        {
            if (EmailAddress.TryNormalize(entry, out var email))
            {
                emails.Add(email);
            }
            else if (!string.IsNullOrWhiteSpace(entry))
            {
                logger.LogWarning("Admin:Emails:{Index} is not a valid email address and is ignored", index);
            }
        }

        if (emails.Count == 0)
        {
            logger.LogWarning("No platform admins are configured (Admin:Emails); nobody can open /admin");
        }

        return emails;
    });

    /// <param name="email">A normalized sign-in email; null (an account without one) is never an admin by email.</param>
    public bool IsAdmin(string? email) => email is not null && _emails.Value.Contains(email);

    /// <summary>For a signed-in account: its email, or while it has none, its old sign-in number (transition only).</summary>
    public bool IsAdmin(string? email, string? phoneNumber) =>
        email is not null ? IsAdmin(email) : phoneNumber is not null && _phones.Value.Contains(phoneNumber);
}

public static class AdminEndpointFilters
{
    /// <summary>Only platform admins; everyone else gets 404, as if the endpoint didn't exist.</summary>
    public static TBuilder RequirePlatformAdmin<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.RequireAuthorization();
        builder.AddEndpointFilter(async (context, next) =>
        {
            var services = context.HttpContext.RequestServices;
            var userId = services.GetRequiredService<ITenantContext>().UserId;
            await using var db = services.GetRequiredService<IPlatformDb>().Create();
            var user = await db.Users.Where(u => u.Id == userId).Select(u => new { u.Email, u.PhoneNumber }).SingleOrDefaultAsync(context.HttpContext.RequestAborted);
            return user is not null && services.GetRequiredService<AdminAccess>().IsAdmin(user.Email, user.PhoneNumber)
                ? await next(context)
                : Problems.NotFound();
        });
        return builder;
    }
}
