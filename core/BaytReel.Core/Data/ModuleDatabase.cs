using BaytReel.Core.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace BaytReel.Core.Data;

/// <summary>
/// A product module's own schema and migrations history (CLAUDE.md, "Modules"). The hosts migrate
/// every registered module after the core.
/// </summary>
public sealed record ModuleDatabase(string Schema, Func<string, DbContext> CreateForMigrations);

public static class ModuleDatabaseExtensions
{
    /// <summary>The migrations history table of a module schema.</summary>
    public const string HistoryTable = "__ef_migrations_history";

    /// <summary>Npgsql and naming settings shared by every context; <paramref name="schema"/> keeps its own history.</summary>
    public static DbContextOptionsBuilder UseBaytReelNpgsql(this DbContextOptionsBuilder options, string connectionString, string schema) =>
        options
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable(HistoryTable, schema))
            .UseSnakeCaseNamingConvention();

    /// <summary>
    /// Registers a module's context as the app role (RLS applies). It shares the request's core
    /// connection, so a module can write its rows and the core's (finding status, audit entries) in
    /// one transaction with <see cref="BeginSharedTransactionAsync{TContext}"/>.
    /// </summary>
    public static IServiceCollection AddModuleDbContext<TContext>(
        this IServiceCollection services, string schema, Func<DbContextOptions<TContext>, ITenantContext, bool, TContext> create)
        where TContext : TenantDbContext
    {
        services.AddScoped(sp =>
        {
            var core = sp.GetRequiredService<CoreDbContext>();
            var options = new DbContextOptionsBuilder<TContext>()
                .UseNpgsql(core.Database.GetDbConnection(), npgsql => npgsql.MigrationsHistoryTable(HistoryTable, schema))
                .UseSnakeCaseNamingConvention()
                .AddInterceptors(sp.GetRequiredService<TenantCommandInterceptor>());
            return create(options.Options, sp.GetRequiredService<ITenantContext>(), false);
        });
        services.AddSingleton(new ModuleDatabase(schema, connectionString =>
        {
            var options = new DbContextOptionsBuilder<TContext>();
            options.UseBaytReelNpgsql(connectionString, schema);
            return create(options.Options, new TenantContext(), true);
        }));
        return services;
    }

    /// <summary>Starts a transaction on the core context and enlists the module context in it.</summary>
    public static async Task<IDbContextTransaction> BeginSharedTransactionAsync<TContext>(
        this CoreDbContext core, TContext module, CancellationToken cancellationToken)
        where TContext : DbContext
    {
        var transaction = await core.Database.BeginTransactionAsync(cancellationToken);
        await module.Database.UseTransactionAsync(transaction.GetDbTransaction(), cancellationToken);
        return transaction;
    }
}
