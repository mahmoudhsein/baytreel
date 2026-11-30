using BaytReel.Core;
using BaytReel.Core.Common;
using BaytReel.Api;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;

var builder = WebApplication.CreateBuilder(args);

static string GetConnectionString(IServiceProvider services) =>
    services.GetRequiredService<IConfiguration>().GetConnectionString("Default") ?? "";

builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();
builder.Services.ConfigureHttpJsonOptions(options => JsonDefaults.Configure(options.SerializerOptions));

builder.Services.AddBaytReelCore(builder.Configuration);

builder.Services.AddHealthChecks()
    .AddNpgSql(GetConnectionString, name: "postgres", tags: ["ready"]);

var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(options =>
    options.AddDefaultPolicy(policy =>
        policy.WithOrigins(allowedOrigins).AllowAnyHeader().AllowAnyMethod()));
builder.Services.AddWebAppHosting();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseWebAppFiles();
app.UseCors();

// Liveness: the process is up. Readiness: dependencies (database) are reachable.
app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });

app.MapGet("/api/info", (IHostEnvironment env) => new { name = "BaytReel API", environment = env.EnvironmentName })
    .WithName("GetInfo");

app.MapWebAppFallback();

app.Run();

// Exposed for WebApplicationFactory in integration tests.
public partial class Program;
