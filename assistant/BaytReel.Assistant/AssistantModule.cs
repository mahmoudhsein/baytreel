using BaytReel.Assistant.Data;
using BaytReel.Assistant.Leads;
using BaytReel.Assistant.WhatsApp;
using BaytReel.Core.Data;
using BaytReel.Assistant.Settings;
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
        services.AddScoped<LeadRouter>();
        services.AddScoped<AutoReplies>();
        services.AddScoped<WhatsAppCloudChannel>();
        services.AddScoped<ZernioChannel>();
        services.AddScoped<IMessagingChannel, ProviderChannel>();
        services.AddHttpClient(WhatsAppCloudChannel.HttpClientName);
        services.AddHttpClient(ZernioChannel.HttpClientName);
        services.AddOptions<ZernioOptions>().BindConfiguration(ZernioOptions.SectionName);
        services.AddScoped<WhatsAppSubscription>();
        services.AddOptions<WhatsAppOptions>().BindConfiguration(WhatsAppOptions.SectionName);
        services.AddJobHandler<SendWhatsAppMessage, SendWhatsAppHandler>(SendWhatsAppHandler.JobType, JobPriority.Interactive);
        services.AddJobHandler<WhatsAppInbound, WhatsAppInboundHandler>(WhatsAppInboundHandler.JobType, JobPriority.Interactive);
        services.AddJobHandler<ZernioInbound, ZernioInboundHandler>(ZernioInboundHandler.JobType, JobPriority.Interactive);
        services.AddJobHandler<AgentAlert, AgentAlertHandler>(AgentAlertHandler.JobType, JobPriority.Interactive);
        services.AddJobHandler<FindMatches, FindMatchesHandler>(FindMatchesHandler.JobType, JobPriority.Interactive);
        return services;
    }

    public static IEndpointRouteBuilder MapAssistantEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapLeadEndpoints();
        app.MapSettingsEndpoints();
        app.MapWhatsAppEndpoints();
        app.MapZernioEndpoints();
        return app;
    }
}
