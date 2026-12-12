using BaytReel.Assistant.Data;
using BaytReel.Assistant.Leads;
using BaytReel.Core.Data;
using BaytReel.Core.Jobs;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Assistant;

/// <summary>BaytReel Assistant (architecture §7, docs/assistant-plan.md): the hosts compose it with <c>AddAssistant()</c> and <c>MapAssistantEndpoints()</c>.</summary>
public static class AssistantModule
{
    public static IServiceCollection AddAssistant(this IServiceCollection services)
    {
        services.AddModuleDbContext<AssistantDbContext>(AssistantDbContext.Schema, (options, tenant, platform) => new AssistantDbContext(options, tenant, platform));
        services.AddJobHandler<FindMatches, FindMatchesHandler>(FindMatchesHandler.JobType, JobPriority.Interactive);
        return services;
    }

    public static IEndpointRouteBuilder MapAssistantEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapLeadEndpoints();
        return app;
    }
}
