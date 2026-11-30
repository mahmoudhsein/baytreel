using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Npgsql;
using Testcontainers.PostgreSql;

namespace BaytReel.Core.Tests.Infrastructure;

/// <summary>
/// One PostgreSQL (pgvector) and one S3 (SeaweedFS) container for the whole run (needs Docker), with
/// the app and platform roles created as in production, plus a default API factory. Tests that change settings or the
/// clock create their own factory with <see cref="CreateFactory"/>.
/// </summary>
public sealed class ApiFixture : IAsyncLifetime
{
    public const string AppPassword = "app_test";
    public const string PlatformPassword = "platform_test";
    public const string StorageAccessKey = "baytreel";
    public const string StorageSecretKey = "baytreel_test_secret";
    public const string StorageBucket = "baytreel-test";
    private const int StoragePort = 8333;

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("pgvector/pgvector:pg17")
        .WithDatabase("baytreel")
        .Build();

    private readonly IContainer _storage = new ContainerBuilder("chrislusf/seaweedfs:4.50")
        .WithPortBinding(StoragePort, assignRandomHostPort: true)
        .WithResourceMapping(
            System.Text.Encoding.UTF8.GetBytes($$"""
                {"identities":[{"name":"test","credentials":[{"accessKey":"{{StorageAccessKey}}","secretKey":"{{StorageSecretKey}}"}],"actions":["Admin","Read","Write","List","Tagging"]}]}
                """),
            "/etc/seaweedfs/s3.json")
        .WithCommand("server", "-dir=/data", "-s3", $"-s3.port={StoragePort}", "-s3.config=/etc/seaweedfs/s3.json", "-volume.max=0")
        .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r
            .ForPort(StoragePort)
            .ForStatusCodeMatching(code => (int)code is >= 200 and < 500)))
        .Build();

    public string StorageUrl => $"http://{_storage.Hostname}:{_storage.GetMappedPublicPort(StoragePort)}";

    public BaytReelApiFactory Factory { get; private set; } = null!;

    /// <summary>Superuser; owns the tables and applies migrations.</summary>
    public string OwnerConnectionString => _postgres.GetConnectionString();

    public string AppConnectionString => WithUser("baytreel_app", AppPassword);

    public string PlatformConnectionString => WithUser("baytreel_platform", PlatformPassword);

    public BaytReelApiFactory CreateFactory(params (string Key, string Value)[] settings) => new(this, settings, null);

    /// <summary>A factory with extra services (test job handlers, fakes).</summary>
    public BaytReelApiFactory CreateFactory(Action<Microsoft.Extensions.DependencyInjection.IServiceCollection> services, params (string Key, string Value)[] settings) =>
        new(this, settings, services);

    public async Task InitializeAsync()
    {
        await Task.WhenAll(_postgres.StartAsync(), _storage.StartAsync());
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
        await _storage.DisposeAsync();
    }

    private string WithUser(string user, string password) =>
        new NpgsqlConnectionStringBuilder(OwnerConnectionString) { Username = user, Password = password }.ConnectionString;
}

[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<ApiFixture>
{
    public const string Name = "api";
}
