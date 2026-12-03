using BaytReel.Core.Data;
using BaytReel.Core.Jobs;
using BaytReel.Fix.Data;
using BaytReel.Fix.Duplicates;
using BaytReel.Fix.Exports;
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
        services.AddJobHandler<BuildFixExport, BuildExportHandler>(BuildExportHandler.JobType, JobPriority.Interactive);
        return services;
    }

    public static IEndpointRouteBuilder MapFixEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapProposalEndpoints();
        app.MapExportEndpoints();
        app.MapDuplicateEndpoints();
        return app;
    }
}
