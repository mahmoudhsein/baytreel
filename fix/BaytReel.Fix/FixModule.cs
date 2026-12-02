using BaytReel.Core.Data;
using BaytReel.Fix.Data;
using BaytReel.Fix.Proposals;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Fix;

/// <summary>BaytReel Fix (architecture §5): the hosts compose it with <c>AddFix()</c> and <c>MapFixEndpoints()</c>.</summary>
public static class FixModule
{
    public static IServiceCollection AddFix(this IServiceCollection services)
    {
        services.AddModuleDbContext<FixDbContext>(FixDbContext.Schema, (options, tenant, platform) => new FixDbContext(options, tenant, platform));
        return services;
    }

    public static IEndpointRouteBuilder MapFixEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapProposalEndpoints();
        return app;
    }
}
