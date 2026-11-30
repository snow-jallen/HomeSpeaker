using HomeSpeaker.Server2.Data;
using HomeSpeaker.Server2.Tests.Photos;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace HomeSpeaker.Server2.Tests.DataLayer;

public sealed class DropThumbnailsMigrationTests : IDisposable
{
    private const string PreviousMigration = "20261116021954_UpdateYourClassicalStreams";

    private readonly TempDirectory directory = new();

    [Fact]
    public async Task ExistingDatabase_LosesTheUnusedThumbnailsTableAndKeepsEverythingElse()
    {
        await using var db = new MusicContext(new DbContextOptionsBuilder<MusicContext>()
            .UseSqlite($"Data Source={Path.Combine(directory.Path, "test.db")}")
            .Options);
        await db.Database.GetService<IMigrator>().MigrateAsync(PreviousMigration);
        await db.Database.ExecuteSqlRawAsync("INSERT INTO Thumbnails (Artist, Album, ThumbnailUrl) VALUES ('A', 'B', 'http://x')");
        db.Playlists.Add(new Playlist { Name = "Kept" });
        await db.SaveChangesAsync();

        await db.Database.MigrateAsync();

        Assert.Equal(0L, await countAsync(db, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'Thumbnails'"));
        Assert.Equal(1L, await countAsync(db, "SELECT COUNT(*) FROM Playlists WHERE Name = 'Kept'"));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        directory.Dispose();
    }

    private static async Task<long> countAsync(MusicContext db, string sql)
    {
        var connection = db.Database.GetDbConnection();
        await db.Database.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (long)(await command.ExecuteScalarAsync())!;
    }
}
