using BaytReel.Core.Data;
using BaytReel.Core.Jobs;
using BaytReel.Core.Sources;
using BaytReel.Fix.AiReview;
using BaytReel.Fix.Assignments;
using BaytReel.Fix.Comments;
using BaytReel.Fix.Data;
using BaytReel.Fix.Duplicates;
using BaytReel.Fix.Engagements;
using BaytReel.Fix.Exports;
using BaytReel.Fix.Overview;
using BaytReel.Fix.Proposals;
using BaytReel.Fix.Report;
using BaytReel.Fix.Verification;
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
        services.AddJobHandler<SubmitAiReview, SubmitAiReviewHandler>(SubmitAiReviewHandler.JobType, JobPriority.Bulk);
        services.AddJobHandler<CollectAiReview, CollectAiReviewHandler>(CollectAiReviewHandler.JobType, JobPriority.Bulk);
        services.AddJobHandler<VerifyFixes, VerifyFixesHandler>(VerifyFixesHandler.JobType, JobPriority.Bulk);
        services.AddScoped<ISyncFinishedListener, VerifyAfterSync>();
        services.AddScoped<AiReviewStarter>();
        services.AddScoped<ISyncFinishedListener, AiReviewAfterSync>();
        services.AddOptions<FixPricingOptions>().BindConfiguration(FixPricingOptions.SectionName);
        return services;
    }

    public static IEndpointRouteBuilder MapFixEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapProposalEndpoints();
        app.MapExportEndpoints();
        app.MapDuplicateEndpoints();
        app.MapAiReviewEndpoints();
        app.MapOverviewEndpoints();
        app.MapVerificationEndpoints();
        app.MapReportEndpoints();
        app.MapCommentEndpoints();
        app.MapPresenceEndpoints();
        app.MapEngagementEndpoints();
        return app;
    }
}
