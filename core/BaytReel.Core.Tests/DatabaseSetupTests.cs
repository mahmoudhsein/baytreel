using BaytReel.Core.Data;
using BaytReel.Core.Tests.Infrastructure;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace BaytReel.Core.Tests;

[Collection(ApiCollection.Name)]
public sealed class DatabaseSetupTests(ApiFixture fixture)
{
    private IConfiguration Config(string? appPassword, string? platformPassword = ApiFixture.PlatformPassword) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Migrations"] = fixture.OwnerConnectionString,
            ["Database:AppRolePassword"] = appPassword,
            ["Database:PlatformRolePassword"] = platformPassword,
        }).Build();

    [Fact]
    public async Task Prepare_IsRepeatable_AndKeepsTheRolesUsable()
    {
        await DatabaseSetup.PrepareAsync(Config(ApiFixture.AppPassword));
        await DatabaseSetup.PrepareAsync(Config(ApiFixture.AppPassword));

        await using var conn = new NpgsqlConnection(fixture.AppConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT rolbypassrls OR rolsuper FROM pg_roles WHERE rolname = current_user", conn);
        Assert.False((bool)(await cmd.ExecuteScalarAsync())!);
    }

    [Fact]
    public async Task Prepare_RefusesPasswordsThatWouldNeedQuoting()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseSetup.PrepareAsync(Config("x'; DROP ROLE baytreel_app; --")));
    }

    [Fact]
    public async Task Prepare_DoesNothing_WithoutPasswords()
    {
        await DatabaseSetup.PrepareAsync(Config(null, null));
    }
}
