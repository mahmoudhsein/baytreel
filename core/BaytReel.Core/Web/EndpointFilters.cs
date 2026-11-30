using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Products;
using BaytReel.Core.Tenancy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Core.Web;

public static class EndpointFilters
{
    /// <summary>The request must name an agency the user belongs to (X-Agency-Id), with at least this role.</summary>
    public static TBuilder RequireAgency<TBuilder>(this TBuilder builder, MemberRole minimumRole = MemberRole.Viewer)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.RequireAuthorization();
        builder.AddEndpointFilter(async (context, next) =>
        {
            var tenant = context.HttpContext.RequestServices.GetRequiredService<ITenantContext>();
            if (tenant.AgencyId is null || tenant.Role is not { } role)
            {
                return Problems.WithCode(StatusCodes.Status400BadRequest, ErrorCodes.AgencyRequired, "Choose an agency.");
            }

            if (!role.IsAtLeast(minimumRole))
            {
                return Problems.WithCode(StatusCodes.Status403Forbidden, ErrorCodes.Forbidden, "Your role can't do this.");
            }

            return await next(context);
        });
        return builder;
    }

    /// <summary>
    /// The current agency must have the product enabled; otherwise the endpoint answers 404 as if
    /// it didn't exist. Put it after <see cref="RequireAgency{TBuilder}"/>.
    /// </summary>
    public static TBuilder RequireProduct<TBuilder>(this TBuilder builder, Product product)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.AddEndpointFilter(async (context, next) =>
        {
            var services = context.HttpContext.RequestServices;
            if (services.GetRequiredService<ITenantContext>().AgencyId is null)
            {
                return Problems.NotFound();
            }

            var now = services.GetRequiredService<TimeProvider>().GetUtcNow();
            var row = await services.GetRequiredService<CoreDbContext>().AgencyProducts
                .AsNoTracking()
                .SingleOrDefaultAsync(p => p.Product == product, context.HttpContext.RequestAborted);
            return row is not null && row.IsActiveAt(now) ? await next(context) : Problems.NotFound();
        });
        return builder;
    }
}
