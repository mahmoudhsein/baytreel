using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace BaytReel.Core.Data;

/// <summary>
/// Connection strings: <c>Default</c> (app role, RLS applies), <c>Platform</c> (platform role,
/// cross-agency work) and <c>Migrations</c> (table owner; only for applying migrations).
/// </summary>
public static class DatabaseSetup
{
    public const string AppConnection = "Default";
    public const string PlatformConnection = "Platform";
    public const string MigrationsConnection = "Migrations";

    public const string AppRole = "baytreel_app";
    public const string PlatformRole = "baytreel_platform";

    internal static void Configure(DbContextOptionsBuilder options, string connectionString) =>
        options
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", CoreDbContext.Schema))
            .UseSnakeCaseNamingConvention();

    internal static IServiceCollection AddCoreDatabase(this IServiceCollection services)
    {
        services.AddScoped<TenantContext>();
        services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<TenantContext>());
        services.AddScoped<TenantCommandInterceptor>();

        // The connection string is read when first needed so tests can point at their own database.
        services.AddDbContext<CoreDbContext>((sp, options) =>
        {
            Configure(options, sp.GetRequiredService<IConfiguration>().GetConnectionString(AppConnection) ?? "");
            options.AddInterceptors(sp.GetRequiredService<TenantCommandInterceptor>());
        });
        services.AddScoped<IPlatformDb, PlatformDb>();
        return services;
    }

    /// <summary>Applies pending migrations as the table owner (dev startup, deploy job, tests).</summary>
    public static async Task MigrateAsync(IConfiguration configuration, CancellationToken cancellationToken = default)
    {
        var connectionString = configuration.GetConnectionString(MigrationsConnection);
        if (string.IsNullOrEmpty(connectionString))
        {
            throw new InvalidOperationException($"ConnectionStrings:{MigrationsConnection} is required to apply migrations.");
        }

        var options = new DbContextOptionsBuilder<CoreDbContext>();
        Configure(options, connectionString);
        await using var db = new CoreDbContext(options.Options, new TenantContext(), platform: true);
        await db.Database.MigrateAsync(cancellationToken);
        // Types created by migrations (enums, extensions) must be reloaded by pooled connections.
        NpgsqlConnection.ClearAllPools();
    }
}
