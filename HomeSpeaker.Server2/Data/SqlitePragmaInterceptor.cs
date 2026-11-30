using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace HomeSpeaker.Server2.Data;

/// <summary>
/// Applies the per-connection SQLite settings every time EF opens a connection. Only <c>journal_mode=WAL</c> is stored
/// in the database file (set once at startup); <c>synchronous</c>, <c>cache_size</c>, <c>temp_store</c> and
/// <c>mmap_size</c> belong to a connection, so setting them once would leave every other pooled connection on the
/// defaults (notably <c>synchronous=FULL</c>, an extra fsync on the SD card for every write).
/// </summary>
public sealed class SqlitePragmaInterceptor : DbConnectionInterceptor
{
    /// <summary>
    /// NORMAL sync is safe in WAL mode (a power cut can lose the last commits, never corrupt the file); a 64 MB page
    /// cache; temp tables in memory; 256 MB of memory-mapped reads.
    /// </summary>
    public const string Pragmas = "PRAGMA synchronous=NORMAL; PRAGMA cache_size=-64000; PRAGMA temp_store=MEMORY; PRAGMA mmap_size=268435456;";

    /// <summary>One shared instance: the interceptor has no state.</summary>
    public static SqlitePragmaInterceptor Instance { get; } = new();

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        if (connection is not SqliteConnection)
        {
            return;
        }

        using var command = connection.CreateCommand();
        command.CommandText = Pragmas;
        command.ExecuteNonQuery();
    }

    public override async Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        if (connection is not SqliteConnection)
        {
            return;
        }

        await using var command = connection.CreateCommand();
        command.CommandText = Pragmas;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
