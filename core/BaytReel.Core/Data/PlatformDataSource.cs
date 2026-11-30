using Microsoft.Extensions.Configuration;
using Npgsql;

namespace BaytReel.Core.Data;

/// <summary>
/// Plain Npgsql connections as the platform role, for the job queue's claim and update statements
/// and its LISTEN connection. Same rules as <see cref="IPlatformDb"/>: platform code only.
/// </summary>
public sealed class PlatformDataSource(IConfiguration configuration) : IAsyncDisposable
{
    private readonly Lazy<NpgsqlDataSource> _source = new(() =>
        NpgsqlDataSource.Create(configuration.GetConnectionString(DatabaseSetup.PlatformConnection) ?? ""));

    public NpgsqlDataSource Source => _source.Value;

    public ValueTask<NpgsqlConnection> OpenAsync(CancellationToken cancellationToken) =>
        Source.OpenConnectionAsync(cancellationToken);

    public async ValueTask DisposeAsync()
    {
        if (_source.IsValueCreated)
        {
            await _source.Value.DisposeAsync();
        }
    }
}
