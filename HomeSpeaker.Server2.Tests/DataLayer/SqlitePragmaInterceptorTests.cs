using HomeSpeaker.Server2.Data;
using HomeSpeaker.Server2.Tests.Photos;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace HomeSpeaker.Server2.Tests.DataLayer;

public sealed class SqlitePragmaInterceptorTests : IDisposable
{
    private readonly TempDirectory directory = new();

    [Fact]
    public async Task EveryConnectionGetsThePerConnectionPragmas()
    {
        var options = new DbContextOptionsBuilder<MusicContext>()
            .UseSqlite($"Data Source={Path.Combine(directory.Path, "test.db")}")
            .Options;

        // Two contexts open at once can't share a pooled connection, so the second one is a different connection.
        await using var first = new MusicContext(options);
        await using var second = new MusicContext(options);
        await first.Database.OpenConnectionAsync();
        await second.Database.OpenConnectionAsync();

        foreach (var db in new[] { first, second })
        {
            Assert.Equal(1L, await pragmaAsync(db, "synchronous")); // NORMAL; the default is FULL (2)
            Assert.Equal(-64000L, await pragmaAsync(db, "cache_size"));
            Assert.Equal(2L, await pragmaAsync(db, "temp_store")); // MEMORY
            Assert.Equal(268435456L, await pragmaAsync(db, "mmap_size"));
        }
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        directory.Dispose();
    }

    private static async Task<object?> pragmaAsync(MusicContext db, string name)
    {
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = $"PRAGMA {name}";
        return await command.ExecuteScalarAsync();
    }
}
