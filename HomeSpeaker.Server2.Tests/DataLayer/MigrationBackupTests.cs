using HomeSpeaker.Server2.Data;
using HomeSpeaker.Server2.Tests.Photos;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;

namespace HomeSpeaker.Server2.Tests.DataLayer;

public sealed class MigrationBackupTests : IDisposable
{
    private readonly TempDirectory directory = new();

    private string DatabasePath => Path.Combine(directory.Path, "HomeSpeaker.db");

    [Fact]
    public async Task PendingMigrations_OnAMigratedDatabase_CopyItFirst()
    {
        await using var db = createContext();
        var (previous, next) = lastTwoMigrations(db);
        await db.Database.GetService<IMigrator>().MigrateAsync(previous);
        db.Playlists.Add(new Playlist { Name = "Kept" });
        await db.SaveChangesAsync();

        var backup = await MigrationBackup.BackupIfNeededAsync(db, NullLogger.Instance, CancellationToken.None);

        Assert.Equal($"{DatabasePath}.pre-{next}.bak", backup);
        await using var copy = new SqliteConnection($"Data Source={backup};Pooling=False");
        await copy.OpenAsync();
        Assert.Equal("Kept", await scalarAsync(copy, "SELECT Name FROM Playlists"));
        Assert.Equal(previous, await scalarAsync(copy, "SELECT MigrationId FROM __EFMigrationsHistory ORDER BY MigrationId DESC LIMIT 1"));
    }

    [Fact]
    public async Task NewDatabase_IsNotBackedUp()
    {
        // The app sets WAL (and the settings store makes its table) before migrations run, so the file exists.
        await using (var connection = new SqliteConnection($"Data Source={DatabasePath};Pooling=False"))
        {
            await connection.OpenAsync();
            await scalarAsync(connection, "PRAGMA journal_mode=WAL");
            await scalarAsync(connection, "CREATE TABLE AppSettings (Key TEXT PRIMARY KEY, Value TEXT NOT NULL)");
        }

        await using var db = createContext();

        Assert.Null(await MigrationBackup.BackupIfNeededAsync(db, NullLogger.Instance, CancellationToken.None));
        Assert.Empty(backups());
    }

    [Fact]
    public async Task UpToDateDatabase_IsNotBackedUp()
    {
        await using var db = createContext();
        await db.Database.MigrateAsync();

        Assert.Null(await MigrationBackup.BackupIfNeededAsync(db, NullLogger.Instance, CancellationToken.None));
        Assert.Empty(backups());
    }

    [Fact]
    public async Task ExistingBackupForTheSameMigration_IsKept()
    {
        await using var db = createContext();
        await db.Database.MigrateAsync();
        var path = MigrationBackup.BackupPath(DatabasePath, "20990101000000_Next");
        await File.WriteAllTextAsync(path, "the first attempt's copy");

        var backup = await MigrationBackup.BackupAsync(db, DatabasePath, "20990101000000_Next", NullLogger.Instance, CancellationToken.None);

        Assert.Equal(path, backup);
        Assert.Equal("the first attempt's copy", await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task FailedBackup_ReturnsNullInsteadOfThrowing()
    {
        await using var db = createContext();
        await db.Database.MigrateAsync();
        var unwritable = Path.Combine(directory.Path, "no-such-folder", "HomeSpeaker.db");

        var backup = await MigrationBackup.BackupAsync(db, unwritable, "20990101000000_Next", NullLogger.Instance, CancellationToken.None);

        Assert.Null(backup);
        Assert.False(File.Exists(MigrationBackup.BackupPath(unwritable, "20990101000000_Next")));
    }

    [Fact]
    public async Task NewBackup_KeepsOnlyTheTwoNewest()
    {
        await using var db = createContext();
        await db.Database.MigrateAsync();
        var oldest = writeBackup("20990101000000_A", DateTime.UtcNow.AddDays(-3));
        var older = writeBackup("20990102000000_B", DateTime.UtcNow.AddDays(-2));
        var unrelated = Path.Combine(directory.Path, "Other.db.pre-20990101000000_A.bak");
        await File.WriteAllTextAsync(unrelated, "another database's backup");

        var newest = await MigrationBackup.BackupAsync(db, DatabasePath, "20990103000000_C", NullLogger.Instance, CancellationToken.None);

        Assert.NotNull(newest);
        Assert.Equal([newest!, older], backups().Order(StringComparer.Ordinal).Reverse().ToArray());
        Assert.False(File.Exists(oldest));
        Assert.True(File.Exists(unrelated));
    }

    [Theory]
    [InlineData("Data Source=:memory:")]
    [InlineData("Data Source=shared;Mode=Memory;Cache=Shared")]
    [InlineData("")]
    public void InMemoryDatabases_HaveNoPath(string connectionString) =>
        Assert.Null(MigrationBackup.DatabasePath(connectionString));

    [Fact]
    public void RelativePaths_ResolveAgainstTheWorkingDirectory() =>
        Assert.Equal(Path.GetFullPath("HomeSpeaker.db"), MigrationBackup.DatabasePath("Data Source=HomeSpeaker.db"));

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        directory.Dispose();
    }

    private MusicContext createContext() =>
        new(new DbContextOptionsBuilder<MusicContext>().UseSqlite($"Data Source={DatabasePath}").Options);

    private static (string Previous, string Next) lastTwoMigrations(MusicContext db)
    {
        var all = db.Database.GetMigrations().ToList();
        return (all[^2], all[^1]);
    }

    private string writeBackup(string migrationId, DateTime writtenUtc)
    {
        var path = MigrationBackup.BackupPath(DatabasePath, migrationId);
        File.WriteAllText(path, migrationId);
        File.SetLastWriteTimeUtc(path, writtenUtc);
        return path;
    }

    private string[] backups() => Directory.GetFiles(directory.Path, "HomeSpeaker.db.pre-*.bak");

    private static async Task<object?> scalarAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync();
    }
}
