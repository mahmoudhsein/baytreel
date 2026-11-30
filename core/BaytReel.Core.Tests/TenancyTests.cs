using BaytReel.Core.Data;
using BaytReel.Core.Tenancy;
using BaytReel.Core.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace BaytReel.Core.Tests;

/// <summary>Row-level security is the tenant boundary; these tests check it without the EF filters.</summary>
[Collection(ApiCollection.Name)]
public class TenancyTests(ApiFixture fixture)
{
    private readonly BaytReelApiFactory _factory = fixture.Factory;

    private (IServiceScope Scope, CoreDbContext Db) AppDb(Guid? agencyId)
    {
        var scope = _factory.Services.CreateScope();
        if (agencyId is { } id)
        {
            scope.ServiceProvider.GetRequiredService<TenantContext>().SetAgency(id);
        }

        return (scope, scope.ServiceProvider.GetRequiredService<CoreDbContext>());
    }

    private static Task<int> CountAsync(CoreDbContext db, string sql) =>
        db.Database.SqlQueryRaw<int>(sql).SingleAsync();

    [Fact]
    public async Task WithoutTenant_AppRoleSeesNoRows()
    {
        await _factory.CreateAgencyAsync();
        var (scope, db) = AppDb(null);
        using var _ = scope;

        Assert.Equal(0, await CountAsync(db, "SELECT count(*)::int AS \"Value\" FROM core.agencies"));
        Assert.Equal(0, await CountAsync(db, "SELECT count(*)::int AS \"Value\" FROM core.memberships"));
        Assert.Equal(0, await CountAsync(db, "SELECT count(*)::int AS \"Value\" FROM core.users"));
    }

    [Fact]
    public async Task WithTenant_AppRoleSeesOnlyThatAgency_EvenWithoutEfFilters()
    {
        var a = await _factory.CreateAgencyAsync();
        var b = await _factory.CreateAgencyAsync();
        var (scope, db) = AppDb(a.Id);
        using var _ = scope;

        Assert.Equal(1, await CountAsync(db, "SELECT count(*)::int AS \"Value\" FROM core.agencies"));
        Assert.Equal(0, await CountAsync(db, $"SELECT count(*)::int AS \"Value\" FROM core.memberships WHERE agency_id = '{b.Id}'"));
        Assert.Equal(0, await CountAsync(db, $"SELECT count(*)::int AS \"Value\" FROM core.agency_profiles WHERE agency_id = '{b.Id}'"));
        Assert.Equal(1, await CountAsync(db, "SELECT count(*)::int AS \"Value\" FROM core.users"));
    }

    [Fact]
    public async Task AppRole_CannotWriteRowsForAnotherAgency()
    {
        var a = await _factory.CreateAgencyAsync();
        var b = await _factory.CreateAgencyAsync();
        var (scope, db) = AppDb(a.Id);
        using var _ = scope;

        var ex = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlAsync(
            $"INSERT INTO core.agency_profiles (agency_id, office_phones, updated_at) VALUES ({b.Id}, '{{}}', now())"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);

        var updated = await db.Database.ExecuteSqlAsync($"UPDATE core.agency_profiles SET website = 'https://evil.example' WHERE agency_id = {b.Id}");
        Assert.Equal(0, updated);
    }

    [Fact]
    public async Task AppRole_CannotChangeProductsOrReadSignInCodes()
    {
        var a = await _factory.CreateAgencyAsync();
        var (scope, db) = AppDb(a.Id);
        using var _ = scope;

        var products = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlAsync(
            $"INSERT INTO core.agency_products (agency_id, product, enabled, plan, limits) VALUES ({a.Id}, 'Studio', true, 'free', '{{}}')"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, products.SqlState);

        var otp = await Assert.ThrowsAsync<PostgresException>(() => CountAsync(db, "SELECT count(*)::int AS \"Value\" FROM core.otp_codes"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, otp.SqlState);
    }

    [Fact]
    public async Task TenantSetting_DoesNotLeakToTheNextUseOfAPooledConnection()
    {
        var a = await _factory.CreateAgencyAsync();
        var (scopeA, dbA) = AppDb(a.Id);
        using (scopeA)
        {
            Assert.Equal(1, await CountAsync(dbA, "SELECT count(*)::int AS \"Value\" FROM core.agencies"));
        }

        // A plain connection from the same pool, with no tenant prefix.
        await using var conn = new NpgsqlConnection(fixture.AppConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT current_setting('app.agency_id', true)", conn);
        var value = await cmd.ExecuteScalarAsync();
        Assert.True(value is null or DBNull || (string)value == "");
    }

    [Fact]
    public async Task SavingForAnotherAgency_IsRefusedBeforeTheDatabase()
    {
        var a = await _factory.CreateAgencyAsync();
        var b = await _factory.CreateAgencyAsync();
        var (scope, db) = AppDb(a.Id);
        using var _ = scope;

        db.AgencyProfiles.Add(new Features.Agencies.AgencyProfile { AgencyId = b.Id });

        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public void EveryTenantEntity_HasAQueryFilter()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();

        var missing = db.Model.GetEntityTypes()
            .Where(e => typeof(ITenantOwned).IsAssignableFrom(e.ClrType) && e.GetDeclaredQueryFilters().Count == 0)
            .Select(e => e.ClrType.Name)
            .ToList();

        Assert.Empty(missing);
    }

    [Fact]
    public async Task EveryTableWithAgencyId_HasRowLevelSecurity()
    {
        await using var conn = new NpgsqlConnection(fixture.OwnerConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("""
            SELECT c.relname
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE c.relkind = 'r' AND n.nspname NOT IN ('pg_catalog', 'information_schema')
              AND NOT c.relrowsecurity
              AND c.relname NOT LIKE '\_\_ef%'
            """, conn);
        var withoutRls = new List<string>();
        await using (var reader = await cmd.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync()) withoutRls.Add(reader.GetString(0));
        }

        Assert.Empty(withoutRls);
    }
}
