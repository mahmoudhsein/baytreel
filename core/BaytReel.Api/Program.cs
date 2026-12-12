using BaytReel.Assistant;
using BaytReel.Core;
using BaytReel.Core.Common;
using BaytReel.Api;
using BaytReel.Core.Data;
using BaytReel.Core.Web;
using BaytReel.Fix;
using BaytReel.Studio;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;

var builder = WebApplication.CreateBuilder(args);

static string GetConnectionString(IServiceProvider services) =>
    services.GetRequiredService<IConfiguration>().GetConnectionString("Default") ?? "";

builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();
// Malformed request bodies (bad JSON, unknown enum values) answer 400, not an exception, in every environment.
builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = false);
builder.Services.ConfigureHttpJsonOptions(options => JsonDefaults.Configure(options.SerializerOptions));

builder.Services.AddBaytReelCore(builder.Configuration);
builder.Services.AddBaytReelCoreApi(builder.Configuration, builder.Environment);
builder.Services.AddFix();
builder.Services.AddStudio();
builder.Services.AddAssistant();

builder.Services.AddHealthChecks()
    .AddNpgSql(GetConnectionString, name: "postgres", tags: ["ready"]);

var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(options =>
    options.AddDefaultPolicy(policy =>
        policy.WithOrigins(allowedOrigins).AllowAnyHeader().AllowAnyMethod()));
builder.Services.AddWebAppHosting();

var app = builder.Build();

// Deploys run migrations as a one-off job (`dotnet BaytReel.Api.dll --migrate`), not on start, so
// two replicas never race; development and tests migrate on start.
if (args.Contains("--migrate"))
{
    await DatabaseSetup.PrepareAsync(app.Configuration);
    await DatabaseSetup.MigrateAsync(app.Configuration, app.Services.GetServices<ModuleDatabase>());
    return;
}

if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    await DatabaseSetup.MigrateAsync(app.Configuration, app.Services.GetServices<ModuleDatabase>());
}

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseCorrelationId();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseWebAppFiles();
app.UseCors();
app.UseAuthentication();
app.UseTenancy();
app.UseAuthorization();
app.UseRateLimiter();

// Liveness: the process is up. Readiness: dependencies (database) are reachable.
app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });

app.MapGet("/api/info", (IHostEnvironment env) => new { name = "BaytReel API", environment = env.EnvironmentName })
    .WithName("GetInfo");

app.MapCoreEndpoints();
app.MapFixEndpoints();
app.MapStudioEndpoints();
app.MapAssistantEndpoints();
app.MapWebAppFallback();

app.Run();

// Exposed for WebApplicationFactory in integration tests.
public partial class Program;
