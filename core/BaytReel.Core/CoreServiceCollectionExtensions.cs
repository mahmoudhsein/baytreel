using System.Threading.RateLimiting;
using BaytReel.Core.Ai;
using BaytReel.Core.Audit;
using BaytReel.Core.Checks;
using BaytReel.Core.Common;
using BaytReel.Core.Data;
using BaytReel.Core.Features.Admin;
using BaytReel.Core.Features.Agencies;
using BaytReel.Core.Features.Checks;
using BaytReel.Core.Features.Auth;
using BaytReel.Core.Features.Demo;
using BaytReel.Core.Features.Members;
using BaytReel.Core.Features.Listings;
using BaytReel.Core.Jobs;
using BaytReel.Core.Listings;
using BaytReel.Core.Security;
using BaytReel.Core.Features.Sources;
using BaytReel.Core.Sources;
using BaytReel.Core.Verticals;
using BaytReel.Core.Verticals.RealEstate;
using BaytReel.Core.Verticals.RealEstate.Rules;
using BaytReel.Core.Speech;
using BaytReel.Core.Storage;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace BaytReel.Core;

/// <summary>Registers the shared platform. Both hosts call this, then add the enabled product modules.</summary>
public static class CoreServiceCollectionExtensions
{
    /// <summary>Services both hosts need: database with tenancy, clock, audit log.</summary>
    public static IServiceCollection AddBaytReelCore(this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddOptions<PhoneOptions>().BindConfiguration(PhoneOptions.SectionName);
        services.AddCoreDatabase();
        services.AddScoped<AuditLog>();
        services.AddScoped<Features.Admin.AdminAgencyScope>();
        services.AddScoped<Mail.InboundMailRouter>();
        services.AddScoped<Channels.ChannelRouter>();
        services.AddCoreDataProtection();
        services.AddCoreJobs();
        services.AddCoreAi();
        services.AddCoreStorage();
        services.AddSingleton<VerticalDefinition, RealEstateVertical>();
        services.AddSingleton<VerticalRegistry>();
        services.AddScoped<ListingStore>();
        services.AddScoped<Search.IPropertySearchService, Search.PropertySearchService>();
        services.AddCoreSync();
        services.AddCoreChecks();
        return services;
    }

    /// <summary>The worker host's loops: job slots, scheduler, lease reclaim.</summary>
    public static IServiceCollection AddBaytReelWorker(this IServiceCollection services)
    {
        services.AddHostedService<JobWorkerService>();
        return services;
    }

    private static void AddCoreJobs(this IServiceCollection services)
    {
        services.AddOptions<JobOptions>().BindConfiguration(JobOptions.SectionName);
        services.TryAddSingleton<PlatformDataSource>();
        services.TryAddSingleton<JobTypeRegistry>();
        services.AddScoped<JobContextAccessor>();
        services.AddScoped<IJobContextAccessor>(sp => sp.GetRequiredService<JobContextAccessor>());
        services.AddScoped<IJobQueue, JobQueue>();
        services.AddSingleton<IPlatformJobQueue, PlatformJobQueue>();
        services.TryAddSingleton<JobRunner>();
        services.TryAddSingleton<Scheduler>();
        services.AddJobHandler<ArchiveJobs, ArchiveJobsHandler>(ArchiveJobsHandler.Type, JobPriority.Bulk);
    }

    private static void AddCoreAi(this IServiceCollection services)
    {
        services.AddOptions<AiOptions>().BindConfiguration(AiOptions.SectionName);
        services.AddOptions<AnthropicOptions>().BindConfiguration(AnthropicOptions.SectionName);
        services.TryAddSingleton<IAiProvider, AnthropicAiProvider>();
        services.AddScoped<IAiService, AiService>();
    }

    private static void AddCoreSync(this IServiceCollection services)
    {
        services.AddOptions<FetcherOptions>().BindConfiguration(FetcherOptions.SectionName);
        services.AddOptions<SyncOptions>().BindConfiguration(SyncOptions.SectionName);
        services.TryAddSingleton<ISafeFetcher, SafeFetcher>();
        services.TryAddSingleton<IPageRenderer, NoPageRenderer>(); // the worker adds a browser
        services.AddSingleton<IListingSource, WebsiteSource>();
        services.AddScoped<ReaderMapDetector>();
        services.AddSingleton<IListingSource, ApiSource>();
        services.AddScoped<ApiMapDetector>();
        services.AddOptions<FileSourceOptions>().BindConfiguration(FileSourceOptions.SectionName);
        services.AddScoped<IListingSource, FileSource>();
        services.AddJobHandler<SyncSource, SyncRunner>(SyncRunner.JobType, JobPriority.Bulk, maxAttempts: 3);
        services.AddOptions<RetentionOptions>().BindConfiguration(RetentionOptions.SectionName);
        services.AddJobHandler<DeleteRawPages, RawPageCleanup>(RawPageCleanup.JobType, JobPriority.Bulk, maxAttempts: 3);
    }

    private static void AddCoreChecks(this IServiceCollection services)
    {
        services.AddOptions<CheckOptions>().BindConfiguration(CheckOptions.SectionName);
        foreach (var rule in RealEstateRules.All)
        {
            services.AddSingleton(rule);
        }

        services.AddScoped<DraftPreCheck>();
        services.AddJobHandler<CheckListings, CheckRunner>(CheckRunner.JobType, JobPriority.Bulk, maxAttempts: 3);
    }

    private static void AddCoreStorage(this IServiceCollection services)
    {
        services.AddOptions<StorageOptions>().BindConfiguration(StorageOptions.SectionName).ValidateDataAnnotations().ValidateOnStart();
        services.TryAddSingleton<S3Store>();
        services.AddScoped<IObjectStorage, TenantObjectStorage>();
        services.AddOptions<SpeechOptions>().BindConfiguration(SpeechOptions.SectionName);
        services.TryAddSingleton<ISpeechTranscriber, AzureSpeechTranscriber>();
        services.AddHostedService<StorageStartup>();
    }

    /// <summary>What the API host adds on top: sign-in, tokens, rate limits, admin access.</summary>
    public static IServiceCollection AddBaytReelCoreApi(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        services.AddOptions<OtpOptions>().BindConfiguration(OtpOptions.SectionName).ValidateDataAnnotations().ValidateOnStart();
        services.AddOptions<JwtOptions>().BindConfiguration(JwtOptions.SectionName).ValidateDataAnnotations().ValidateOnStart();
        services.AddOptions<AdminOptions>().BindConfiguration(AdminOptions.SectionName);
        services.AddOptions<ImpersonationOptions>().BindConfiguration(ImpersonationOptions.SectionName);
        services.AddScoped<OtpService>();
        services.AddOptions<PasswordOptions>().BindConfiguration(PasswordOptions.SectionName).ValidateDataAnnotations().ValidateOnStart();
        services.AddSingleton<PasswordHasher>();
        services.AddSingleton<TokenService>();
        services.AddSingleton<AdminAccess>();
        services.AddSingleton<AdminPasswordBootstrap>();
        services.AddHostedService(sp => sp.GetRequiredService<AdminPasswordBootstrap>());

        // Staging only: a demo sign-in with a fixed code and a demo agency of fictional listings.
        DemoAccount.Validate(configuration);
        services.AddOptions<DemoOptions>().BindConfiguration(DemoOptions.SectionName);
        services.AddSingleton<DemoAccount>();
        if (configuration.GetValue<bool>($"{DemoOptions.SectionName}:{nameof(DemoOptions.Enabled)}"))
        {
            services.AddSingleton<DemoSeeder>();
            services.AddHostedService(sp => sp.GetRequiredService<DemoSeeder>());
        }

        var sender = configuration[$"{OtpOptions.SectionName}:{nameof(OtpOptions.Sender)}"] ?? OtpSenders.Smtp;
        if (sender == OtpSenders.Log)
        {
            if (environment.IsProduction())
            {
                throw new InvalidOperationException("Otp:Sender 'Log' is for development only. Use 'Smtp' in production.");
            }

            services.AddSingleton<IOtpSender, LogOtpSender>();
        }
        else if (sender == OtpSenders.Smtp && string.IsNullOrWhiteSpace(configuration[$"{EmailOptions.SectionName}:{nameof(EmailOptions.Host)}"]))
        {
            // No mail server yet (a new environment): the API still starts, so the demo and open sessions work,
            // but every sign-in code answers otp_delivery_failed until Email:* is set.
            services.AddSingleton<IOtpSender, UnconfiguredOtpSender>();
        }
        else if (sender == OtpSenders.Smtp)
        {
            services.AddOptions<EmailOptions>().BindConfiguration(EmailOptions.SectionName).ValidateDataAnnotations()
                .Validate(email => email.UseTls || environment.IsDevelopment(), "Email:UseTls must be on outside development.")
                .ValidateOnStart();
            services.AddSingleton<IOtpSender, SmtpOtpSender>();
        }
        else
        {
            throw new InvalidOperationException($"Unknown Otp:Sender '{sender}'. Use '{OtpSenders.Log}' or '{OtpSenders.Smtp}'.");
        }

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<JwtOptions>>((bearer, jwt) =>
            {
                bearer.MapInboundClaims = false;
                bearer.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuer = jwt.Value.Issuer,
                    ValidAudience = jwt.Value.Audience,
                    IssuerSigningKey = jwt.Value.GetSecurityKey(),
                    ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                    NameClaimType = JwtRegisteredClaimNames.Sub,
                    ClockSkew = TimeSpan.FromMinutes(1),
                };
                bearer.Events = new JwtBearerEvents { OnTokenValidated = SessionEndpoints.ValidateAsync };
            });
        services.AddAuthorization();

        services.AddOptions<RateLimitOptions>().BindConfiguration(RateLimitOptions.SectionName);
        services.AddRateLimiter(limiter =>
        {
            limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            // Sign-in: per IP, strict.
            limiter.AddPolicy(AuthEndpoints.OtpRateLimitPolicy, http =>
            {
                var otp = http.RequestServices.GetRequiredService<IOptions<OtpOptions>>().Value;
                return RateLimitPartition.GetFixedWindowLimiter(
                    http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = otp.IpPermitLimit, Window = otp.IpWindow });
            });

            // Everything else: per signed-in user, or per IP when anonymous.
            limiter.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http =>
            {
                var limits = http.RequestServices.GetRequiredService<IOptions<RateLimitOptions>>().Value;
                var key = http.User.FindFirst(JwtRegisteredClaimNames.Sub)?.Value is { } sub
                    ? "user:" + sub
                    : "ip:" + (http.Connection.RemoteIpAddress?.ToString() ?? "unknown");
                return RateLimitPartition.GetFixedWindowLimiter(key,
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = limits.PermitLimit, Window = limits.Window });
            });

            limiter.OnRejected = async (context, cancellationToken) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    context.HttpContext.Response.Headers.RetryAfter = ((int)retryAfter.TotalSeconds).ToString();
                }

                await Problems.WithCode(StatusCodes.Status429TooManyRequests, ErrorCodes.RateLimited, "Too many requests. Try again later.")
                    .ExecuteAsync(context.HttpContext);
            };
        });

        return services;
    }

    public static IEndpointRouteBuilder MapCoreEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapAuthEndpoints();
        app.MapAgencyEndpoints();
        app.MapMemberEndpoints();
        app.MapAdminEndpoints();
        app.MapAdminJobEndpoints();
        app.MapAdminCostEndpoints();
        app.MapAdminUserEndpoints();
        app.MapAdminSourceEndpoints();
        app.MapImpersonationEndpoints();
        app.MapListingEndpoints();
        app.MapSourceEndpoints();
        app.MapFindingEndpoints();
        app.MapDemoEndpoints();
        return app;
    }
}

public sealed class RateLimitOptions
{
    public const string SectionName = "RateLimits";

    /// <summary>Requests per user (or per IP when anonymous) per <see cref="Window"/>.</summary>
    public int PermitLimit { get; set; } = 300;

    public TimeSpan Window { get; set; } = TimeSpan.FromMinutes(1);
}
