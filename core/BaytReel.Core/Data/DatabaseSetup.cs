using System.Text;
using System.Text.RegularExpressions;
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

    /// <summary>
    /// Deploy job only (<c>--migrate</c>): creates the app and platform roles, or resets their
    /// passwords, from <c>Database:AppRolePassword</c> / <c>Database:PlatformRolePassword</c>, and the
    /// extensions the platform uses. Locally <c>dev/postgres-init.sql</c> does the same. Safe to repeat.
    /// </summary>
    public static async Task PrepareAsync(IConfiguration configuration, CancellationToken cancellationToken = default)
    {
        (string Role, string? Password)[] roles =
            [(AppRole, configuration["Database:AppRolePassword"]), (PlatformRole, configuration["Database:PlatformRolePassword"])];
        if (roles.All(r => string.IsNullOrEmpty(r.Password)))
        {
            return;
        }

        var sql = new StringBuilder("""
            CREATE EXTENSION IF NOT EXISTS vector;
            CREATE EXTENSION IF NOT EXISTS pg_trgm;
            CREATE EXTENSION IF NOT EXISTS unaccent;

            """);
        foreach (var (role, password) in roles)
        {
            // DDL takes no parameters, so the password must be plain letters and digits.
            if (password is null || !Regex.IsMatch(password, "^[A-Za-z0-9_]{8,128}$"))
            {
                throw new InvalidOperationException($"The password for {role} must be 8 to 128 letters, digits or '_'.");
            }

            sql.Append($$"""
                DO $$
                BEGIN
                    IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = '{{role}}') THEN
                        CREATE ROLE {{role}} LOGIN PASSWORD '{{password}}' NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS;
                    ELSE
                        ALTER ROLE {{role}} WITH LOGIN PASSWORD '{{password}}';
                    END IF;
                    EXECUTE format('GRANT CONNECT ON DATABASE %I TO {{role}}', current_database());
                END $$;

                """);
        }

        await using var conn = new NpgsqlConnection(configuration.GetConnectionString(MigrationsConnection)
            ?? throw new InvalidOperationException($"ConnectionStrings:{MigrationsConnection} is required."));
        await conn.OpenAsync(cancellationToken);
        await using var cmd = new NpgsqlCommand(sql.ToString(), conn);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Applies pending migrations as the table owner (dev startup, deploy job, tests).</summary>
    public static async Task MigrateAsync(IConfiguration configuration, CancellationToken cancellationToken = default) =>
        await MigrateAsync(configuration, [], cancellationToken);

    /// <summary>Applies the core's pending migrations, then each product module's (own schema and history).</summary>
    public static async Task MigrateAsync(IConfiguration configuration, IEnumerable<ModuleDatabase> modules, CancellationToken cancellationToken = default)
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
        foreach (var module in modules)
        {
            await using var moduleDb = module.CreateForMigrations(connectionString);
            await moduleDb.Database.MigrateAsync(cancellationToken);
        }

        // Types created by migrations (enums, extensions) must be reloaded by pooled connections.
        NpgsqlConnection.ClearAllPools();
    }
}
