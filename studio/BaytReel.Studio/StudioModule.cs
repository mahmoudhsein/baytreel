using BaytReel.Core.Data;
using BaytReel.Core.Jobs;
using BaytReel.Studio.Data;
using BaytReel.Studio.Drafts;
using BaytReel.Studio.Inbound;
using BaytReel.Studio.Social;
using BaytReel.Studio.Social.Share;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Studio;

/// <summary>BaytReel Studio (architecture §6): the hosts compose it with <c>AddStudio()</c> and <c>MapStudioEndpoints()</c>.</summary>
public static class StudioModule
{
    public static IServiceCollection AddStudio(this IServiceCollection services)
    {
        services.AddModuleDbContext<StudioDbContext>(StudioDbContext.Schema, (options, tenant, platform) => new StudioDbContext(options, tenant, platform));
        services.AddJobHandler<WriteDraft, WriteDraftHandler>(WriteDraftHandler.JobType, JobPriority.Interactive);
        services.AddJobHandler<ProcessInboundEmail, ProcessInboundEmailHandler>(ProcessInboundEmailHandler.JobType, JobPriority.Interactive);
        services.AddJobHandler<WritePost, WritePostHandler>(WritePostHandler.JobType, JobPriority.Interactive);
        services.AddJobHandler<PublishPublication, PublishPublicationHandler>(PublishPublicationHandler.JobType, JobPriority.Interactive);
        services.AddJobHandler<ProcessSocialEvent, ProcessSocialEventHandler>(ProcessSocialEventHandler.JobType, JobPriority.Interactive);
        services.AddScoped<ListingPhotoCopier>();
        services.AddScoped<ZernioSocialClient>();
        services.AddHttpClient(ZernioSocialClient.HttpClientName);
        services.AddOptions<SocialShareOptions>().BindConfiguration(SocialShareOptions.SectionName)
            .PostConfigure<Microsoft.Extensions.Configuration.IConfiguration>(SocialShareOptions.FillFromAssistant);
        services.AddOptions<StudioInboundOptions>().BindConfiguration(StudioInboundOptions.SectionName);
        services.AddOptions<StudioVoiceOptions>().BindConfiguration(StudioVoiceOptions.SectionName);
        services.AddOptions<StudioPhotoOptions>().BindConfiguration(StudioPhotoOptions.SectionName);
        services.AddOptions<StudioInboxOptions>().BindConfiguration(StudioInboxOptions.SectionName);
        return services;
    }

    public static IEndpointRouteBuilder MapStudioEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapDraftEndpoints();
        app.MapPhotoEndpoints();
        app.MapVoiceNoteEndpoints();
        app.MapInboundEmailEndpoints();
        app.MapSocialPostEndpoints();
        app.MapSocialConnectEndpoints();
        app.MapSocialShareEndpoints();
        app.MapSocialWebhook();
        return app;
    }
}
