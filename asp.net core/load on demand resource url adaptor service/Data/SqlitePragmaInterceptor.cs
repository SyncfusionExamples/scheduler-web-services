using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace SchedulerService.Api.Data;

/// <summary>
/// Sets PRAGMA read_uncommitted on every SQLite connection. In shared-cache mode a reader otherwise waits for a
/// writer's table lock, and Microsoft.Data.Sqlite retries such waits in 150 ms steps, which would show up as
/// latency spikes in mixed read/write tests. Saves are short and serialised, so reading uncommitted rows is harmless.
/// </summary>
public sealed class SqlitePragmaInterceptor : DbConnectionInterceptor
{
    private const string Pragma = "PRAGMA read_uncommitted = 1;";

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        using var command = connection.CreateCommand();
        command.CommandText = Pragma;
        command.ExecuteNonQuery();
    }

    public override async Task ConnectionOpenedAsync(
        DbConnection connection,
        ConnectionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = Pragma;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
