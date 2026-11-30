using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Tenancy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace BaytReel.Core.Features.Admin;

public sealed class AdminOptions
{
    public const string SectionName = "Admin";

    /// <summary>Sign-in numbers (E.164) of BaytReel staff who may open the platform admin pages.</summary>
    public string[] PhoneNumbers { get; set; } = [];
}

public sealed class AdminAccess(IOptions<AdminOptions> options)
{
    public bool IsAdmin(string phoneNumber) => options.Value.PhoneNumbers.Contains(phoneNumber);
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
