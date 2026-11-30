using System.Data.Common;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace BaytReel.Core.Tenancy;

/// <summary>
/// Sets <c>app.agency_id</c> and <c>app.user_id</c> on the connection for as long as EF holds it,
/// so the Postgres RLS policies see the current tenant.
/// </summary>
/// <remarks>
/// EF opens a connection for each operation and closes it right after. The tenant is set when the
/// connection opens and cleared when it closes, and Npgsql also resets session state (DISCARD ALL)
/// before a pooled connection is reused, so a tenant never carries over to the next use. If the
/// tenant changes while a connection is open (it can only go from none to one agency), the next
/// command applies the new value first. With no tenant set the policies match no tenant rows.
/// </remarks>
public sealed class TenantCommandInterceptor(ITenantContext tenant) : DbConnectionInterceptor, IDbCommandInterceptor
{
    private readonly ConditionalWeakTable<DbConnection, Applied> _applied = new();

    private sealed record Applied(Guid? AgencyId, Guid? UserId);

    public override async Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default) =>
        await ApplyAsync(connection, null, cancellationToken);

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData) =>
        ApplyAsync(connection, null, CancellationToken.None).GetAwaiter().GetResult();

    public override async ValueTask<InterceptionResult> ConnectionClosingAsync(DbConnection connection, ConnectionEventData eventData, InterceptionResult result)
    {
        await ClearAsync(connection);
        return result;
    }

    public override InterceptionResult ConnectionClosing(DbConnection connection, ConnectionEventData eventData, InterceptionResult result)
    {
        ClearAsync(connection).GetAwaiter().GetResult();
        return result;
    }

    // Commands: re-apply only if the tenant changed since the connection was opened.
    public InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        EnsureCurrentAsync(command, CancellationToken.None).GetAwaiter().GetResult();
        return result;
    }

    public async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        await EnsureCurrentAsync(command, cancellationToken);
        return result;
    }

    public InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        EnsureCurrentAsync(command, CancellationToken.None).GetAwaiter().GetResult();
        return result;
    }

    public async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        await EnsureCurrentAsync(command, cancellationToken);
        return result;
    }

    public InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
    {
        EnsureCurrentAsync(command, CancellationToken.None).GetAwaiter().GetResult();
        return result;
    }

    public async ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        await EnsureCurrentAsync(command, cancellationToken);
        return result;
    }

    private async Task EnsureCurrentAsync(DbCommand command, CancellationToken cancellationToken)
    {
        if (command.Connection is not { } connection)
        {
            return;
        }

        var current = new Applied(tenant.AgencyId, tenant.UserId);
        if (!_applied.TryGetValue(connection, out var applied) || applied != current)
        {
            await ApplyAsync(connection, command.Transaction, cancellationToken);
        }
    }

    private async Task ApplyAsync(DbConnection connection, DbTransaction? transaction, CancellationToken cancellationToken)
    {
        var values = new Applied(tenant.AgencyId, tenant.UserId);
        await SetAsync(connection, transaction, values.AgencyId?.ToString("D") ?? "", values.UserId?.ToString("D") ?? "", cancellationToken);
        _applied.AddOrUpdate(connection, values);
    }

    private async Task ClearAsync(DbConnection connection)
    {
        if (_applied.TryGetValue(connection, out var applied) && applied != new Applied(null, null))
        {
            try
            {
                await SetAsync(connection, null, "", "", CancellationToken.None);
            }
            catch (DbException)
            {
                // A broken connection isn't reused; Npgsql's reset covers pooled ones.
            }
        }

        _applied.Remove(connection);
    }

    private static async Task SetAsync(DbConnection connection, DbTransaction? transaction, string agencyId, string userId, CancellationToken cancellationToken)
    {
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "SELECT set_config('app.agency_id', @agency, false), set_config('app.user_id', @user, false)";
        var agency = cmd.CreateParameter();
        agency.ParameterName = "agency";
        agency.Value = agencyId;
        cmd.Parameters.Add(agency);
        var user = cmd.CreateParameter();
        user.ParameterName = "user";
        user.Value = userId;
        cmd.Parameters.Add(user);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    // IDbCommandInterceptor members we don't use keep their default (pass-through) implementations.
}
