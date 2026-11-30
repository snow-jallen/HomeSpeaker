using HomeSpeaker.Server2.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace HomeSpeaker.Server2.Tests;

/// <summary>
/// Hands out a new <see cref="MusicContext"/> over one open SQLite connection (usually <c>:memory:</c>), the way the app's
/// factory hands out a context per operation. The caller owns and disposes the connection.
/// </summary>
public sealed class TestDbContextFactory : IDbContextFactory<MusicContext>
{
    private readonly DbContextOptions<MusicContext> options;

    public TestDbContextFactory(SqliteConnection connection)
    {
        options = new DbContextOptionsBuilder<MusicContext>().UseSqlite(connection).Options;
    }

    public MusicContext CreateDbContext() => new(options);
}
