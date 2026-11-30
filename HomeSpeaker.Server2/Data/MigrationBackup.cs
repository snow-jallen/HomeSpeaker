using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace HomeSpeaker.Server2.Data;

/// <summary>
/// Copies the database aside before migrations run, so a bad migration that reaches every household through the
/// nightly update can be undone by putting the copy back. The copy is <c>&lt;db file&gt;.pre-&lt;first pending
/// migration&gt;.bak</c> next to the database, made with <c>VACUUM INTO</c> (a consistent snapshot, safe while WAL is
/// on); only the newest <see cref="KeepCount"/> are kept.
/// </summary>
public static class MigrationBackup
{
    /// <summary>How many backups stay on disk; older ones are deleted after a new one is made.</summary>
    public const int KeepCount = 2;

    private const string BackupExtension = ".bak";

    /// <summary>
    /// Backs the database up when migrations are pending and it already holds migrated data (a brand-new database
    /// has nothing to lose). Returns the backup's path, or null when none was needed or it failed; a failure (a full
    /// disk, say) is logged and never stops startup.
    /// </summary>
    public static async Task<string?> BackupIfNeededAsync(MusicContext db, ILogger logger, CancellationToken cancellationToken)
    {
        try
        {
            var pending = (await db.Database.GetPendingMigrationsAsync(cancellationToken)).ToList();
            if (pending.Count == 0)
            {
                return null;
            }

            var path = DatabasePath(db.Database.GetConnectionString());
            if (path is null || !File.Exists(path))
            {
                return null;
            }

            if (!(await db.Database.GetAppliedMigrationsAsync(cancellationToken)).Any())
            {
                return null;
            }

            return await BackupAsync(db, path, pending[0], logger, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "*** Could not check whether the database needs a backup before migrating. Migrating anyway, WITHOUT a backup.");
            return null;
        }
    }

    /// <summary>Makes the backup taken before <paramref name="firstPendingMigration"/> and prunes old ones.</summary>
    public static async Task<string?> BackupAsync(MusicContext db, string databasePath, string firstPendingMigration, ILogger logger, CancellationToken cancellationToken)
    {
        var backupPath = BackupPath(databasePath, firstPendingMigration);
        if (File.Exists(backupPath))
        {
            // An earlier start already copied the database before this migration (and then failed): that copy is the
            // one taken before any attempt, so keep it.
            logger.LogWarning("Database backup {BackupPath} already exists from an earlier start; keeping it", backupPath);
            return backupPath;
        }

        try
        {
            await db.Database.ExecuteSqlAsync($"VACUUM INTO {backupPath}", cancellationToken);
            logger.LogInformation("Backed up the database to {BackupPath} before applying migration {Migration}", backupPath, firstPendingMigration);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            deleteQuietly(backupPath);
            logger.LogError(ex,
                "*** Could not back up the database to {BackupPath} before applying migration {Migration}. Migrating anyway, WITHOUT a backup. Check free disk space.",
                backupPath, firstPendingMigration);
            return null;
        }

        Prune(databasePath, KeepCount, logger);
        return backupPath;
    }

    /// <summary>The database file a SQLite connection string points at, or null for an in-memory database.</summary>
    public static string? DatabasePath(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return null;
        }

        var builder = new SqliteConnectionStringBuilder(connectionString);
        var dataSource = builder.DataSource;
        if (string.IsNullOrWhiteSpace(dataSource)
            || builder.Mode == SqliteOpenMode.Memory
            || string.Equals(dataSource, ":memory:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        // SQLite resolves a relative path against the working directory, and so does GetFullPath.
        return Path.GetFullPath(dataSource);
    }

    public static string BackupPath(string databasePath, string migrationId) =>
        $"{databasePath}.pre-{migrationId}{BackupExtension}";

    /// <summary>Deletes all but the newest <paramref name="keep"/> backups of the database.</summary>
    public static void Prune(string databasePath, int keep, ILogger logger)
    {
        var directory = Path.GetDirectoryName(databasePath);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
        {
            return;
        }

        var pattern = Path.GetFileName(databasePath) + ".pre-*" + BackupExtension;
        var old = new DirectoryInfo(directory)
            .GetFiles(pattern)
            .OrderByDescending(file => file.LastWriteTimeUtc)
            .ThenByDescending(file => file.Name, StringComparer.Ordinal)
            .Skip(keep);
        foreach (var file in old)
        {
            try
            {
                file.Delete();
                logger.LogInformation("Deleted old database backup {BackupPath}", file.FullName);
            }
            catch (IOException ex)
            {
                logger.LogWarning(ex, "Could not delete old database backup {BackupPath}", file.FullName);
            }
            catch (UnauthorizedAccessException ex)
            {
                logger.LogWarning(ex, "Could not delete old database backup {BackupPath}", file.FullName);
            }
        }
    }

    private static void deleteQuietly(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // Best effort: a half-written backup is only wasted space.
        }
        catch (UnauthorizedAccessException)
        {
            // Same.
        }
    }
}
