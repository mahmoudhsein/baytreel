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

    /// <summary>Sign-in numbers (E.164) of BaytReel staff who may open the platform admin pages.</summary>
    public string[] PhoneNumbers { get; set; } = [];
}

public sealed class AdminAccess(IOptions<AdminOptions> options, IOptions<PhoneOptions> phoneOptions, ILogger<AdminAccess> logger)
{
    // Settings are typed by hand ("71 557 121", "0096171557121"), so they are normalized like a
    // sign-in number; an entry that isn't a phone number is skipped and logged without its value.
    private readonly Lazy<HashSet<string>> _numbers = new(() =>
    {
        var numbers = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (entry, index) in options.Value.PhoneNumbers.Select((n, i) => (n, i)))
        {
            if (PhoneNumberNormalizer.TryNormalize(entry, phoneOptions.Value.DefaultRegion, out var e164))
            {
                numbers.Add(e164);
            }
            else if (!string.IsNullOrWhiteSpace(entry))
            {
                logger.LogWarning("Admin:PhoneNumbers:{Index} is not a valid phone number and is ignored", index);
            }
        }

        if (numbers.Count == 0)
        {
            logger.LogWarning("No platform admins are configured (Admin:PhoneNumbers); nobody can open /admin");
        }

        return numbers;
    });

    public bool IsAdmin(string phoneNumber) => _numbers.Value.Contains(phoneNumber);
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
            var phone = await db.Users.Where(u => u.Id == userId).Select(u => u.PhoneNumber).SingleOrDefaultAsync(context.HttpContext.RequestAborted);
            return phone is not null && services.GetRequiredService<AdminAccess>().IsAdmin(phone)
                ? await next(context)
                : Problems.NotFound();
        });
        return builder;
    }
}
