using System.Security.Claims;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Tenancy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;

namespace BaytReel.Core.Web;

/// <summary>
/// Sets <see cref="ITenantContext"/> for a request: the user from the token, and the agency from
/// the <c>X-Agency-Id</c> header after checking the user is a member. An agency the user doesn't
/// belong to answers 404, exactly like one that doesn't exist.
/// </summary>
public static class TenantMiddleware
{
    public const string AgencyHeader = "X-Agency-Id";

    public static IApplicationBuilder UseTenancy(this IApplicationBuilder app) =>
        app.Use(async (http, next) =>
        {
            var tenant = http.RequestServices.GetRequiredService<TenantContext>();
            if (http.User.Identity?.IsAuthenticated == true
                && Guid.TryParse(http.User.FindFirstValue(JwtRegisteredClaimNames.Sub), out var userId))
            {
                tenant.SetUser(userId);

                if (http.Request.Headers.TryGetValue(AgencyHeader, out var header))
                {
                    if (!Guid.TryParse(header.ToString(), out var agencyId)
                        || await FindRoleAsync(http, userId, agencyId) is not { } role)
                    {
                        await Problems.NotFound().ExecuteAsync(http);
                        return;
                    }

                    tenant.SetAgency(agencyId, role);
                }
            }

            await next(http);
        });

    private static async Task<MemberRole?> FindRoleAsync(HttpContext http, Guid userId, Guid agencyId)
    {
        await using var db = http.RequestServices.GetRequiredService<IPlatformDb>().Create();
        return await db.Memberships
            .Where(m => m.UserId == userId && m.AgencyId == agencyId
                && db.Agencies.Any(a => a.Id == agencyId && a.Status == Features.Agencies.AgencyStatus.Active))
            .Select(m => (MemberRole?)m.Role)
            .SingleOrDefaultAsync(http.RequestAborted);
    }
}
