using Npgsql;
using Testcontainers.PostgreSql;

namespace BaytReel.Core.Tests.Infrastructure;

/// <summary>
/// One PostgreSQL (pgvector) container for the whole run (needs Docker), with the app and platform
/// roles created as in production, plus a default API factory. Tests that change settings or the
/// clock create their own factory with <see cref="CreateFactory"/>.
/// </summary>
public sealed class ApiFixture : IAsyncLifetime
{
    public const string AppPassword = "app_test";
    public const string PlatformPassword = "platform_test";

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("pgvector/pgvector:pg17")
        .WithDatabase("baytreel")
        .Build();

    public BaytReelApiFactory Factory { get; private set; } = null!;

    /// <summary>Superuser; owns the tables and applies migrations.</summary>
    public string OwnerConnectionString => _postgres.GetConnectionString();

    public string AppConnectionString => WithUser("baytreel_app", AppPassword);

    public string PlatformConnectionString => WithUser("baytreel_platform", PlatformPassword);

    public BaytReelApiFactory CreateFactory(params (string Key, string Value)[] settings) => new(this, settings);

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();
        await using (var conn = new NpgsqlConnection(OwnerConnectionString))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                CREATE ROLE baytreel_app LOGIN PASSWORD '{AppPassword}' NOSUPERUSER NOBYPASSRLS;
                CREATE ROLE baytreel_platform LOGIN PASSWORD '{PlatformPassword}' NOSUPERUSER NOBYPASSRLS;
                """;
            await cmd.ExecuteNonQueryAsync();
        }

        Factory = CreateFactory();
        _ = Factory.Server; // starts the host, which applies migrations
    }

    public async Task DisposeAsync()
    {
        await Factory.DisposeAsync();
        await _postgres.DisposeAsync();
    }

    private string WithUser(string user, string password) =>
        new NpgsqlConnectionStringBuilder(OwnerConnectionString) { Username = user, Password = password }.ConnectionString;
}

[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<ApiFixture>
{
    public const string Name = "api";
}
