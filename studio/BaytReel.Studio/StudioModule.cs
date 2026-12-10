using BaytReel.Studio.Drafts;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Studio;

/// <summary>BaytReel Studio (architecture §6): the hosts compose it with <c>AddStudio()</c> and <c>MapStudioEndpoints()</c>.</summary>
public static class StudioModule
{
    public static IServiceCollection AddStudio(this IServiceCollection services)
    {
        services.AddOptions<StudioInboxOptions>().BindConfiguration(StudioInboxOptions.SectionName);
        return services;
    }

    public static IEndpointRouteBuilder MapStudioEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapDraftEndpoints();
        return app;
    }
}
