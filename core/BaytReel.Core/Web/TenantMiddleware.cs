using System.Security.Claims;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Features.Admin;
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

                // Account and platform endpoints never act for an agency, so a stale header (or a support view) doesn't touch them.
                if (!IsUserLevel(http.Request.Path) && http.Request.Headers.TryGetValue(AgencyHeader, out var header))
                {
                    if (!Guid.TryParse(header.ToString(), out var agencyId))
                    {
                        await Problems.NotFound().ExecuteAsync(http);
                        return;
                    }

                    if (await FindRoleAsync(http, userId, agencyId) is { } role)
                    {
                        tenant.SetAgency(agencyId, role);
                    }
                    else if (await ImpersonationAccess.FindActiveAsync(http, userId, agencyId) is { } impersonationId)
                    {
                        // Support view: read-only whatever the endpoint, and each request is audited.
                        if (!HttpMethods.IsGet(http.Request.Method) && !HttpMethods.IsHead(http.Request.Method))
                        {
                            await Problems.WithCode(StatusCodes.Status403Forbidden, ImpersonationAccess.ReadOnlyCode,
                                "Support view is read-only.").ExecuteAsync(http);
                            return;
                        }

                        tenant.SetAgency(agencyId, MemberRole.Viewer);
                        tenant.SetImpersonation(impersonationId);
                        await ImpersonationAccess.AuditRequestAsync(http, agencyId, impersonationId);
                    }
                    else
                    {
                        await Problems.NotFound().ExecuteAsync(http);
                        return;
                    }
                }
            }

            await next(http);
        });

    private static readonly string[] UserLevelPrefixes = ["/api/admin", "/api/auth", "/api/me"];

    private static bool IsUserLevel(PathString path) => UserLevelPrefixes.Any(p => path.StartsWithSegments(p, StringComparison.OrdinalIgnoreCase));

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
