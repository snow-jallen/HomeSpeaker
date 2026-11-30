using HomeSpeaker.Server2.Data;
using HomeSpeaker.Server2.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace HomeSpeaker.Server2.Tests.DataLayer;

public class DataLayerAppTests
{
    [Fact]
    public async Task App_OffersTheFactoryAndAScopedContext()
    {
        using var factory = new TestServerFactory();

        // Development turns on ValidateScopes/ValidateOnBuild, so the app booting at all means the registrations agree.
        Assert.True(factory.Services.GetRequiredService<IHostEnvironment>().IsDevelopment());
        Assert.NotNull(factory.Services.GetRequiredService<IDbContextFactory<MusicContext>>());

        await using var scope = factory.Services.CreateAsyncScope();
        var scoped = scope.ServiceProvider.GetRequiredService<MusicContext>();
        Assert.Same(scoped, scope.ServiceProvider.GetRequiredService<MusicContext>());
        Assert.Empty(await scoped.Database.GetPendingMigrationsAsync());
    }

    [Fact]
    public async Task App_DatabaseIsInWalMode()
    {
        using var factory = new TestServerFactory();
        await using var db = await factory.Services.GetRequiredService<IDbContextFactory<MusicContext>>().CreateDbContextAsync();
        await db.Database.OpenConnectionAsync();
        await using var command = db.Database.GetDbConnection().CreateCommand();

        command.CommandText = "PRAGMA journal_mode";
        Assert.Equal("wal", await command.ExecuteScalarAsync());
        command.CommandText = "PRAGMA synchronous";
        Assert.Equal(1L, await command.ExecuteScalarAsync());
    }

    [Fact]
    public async Task LongLivedScope_SeesChangesMadeElsewhere()
    {
        using var factory = new TestServerFactory();

        // A Blazor circuit keeps one scope for days; the API and other devices change rows meanwhile.
        await using var circuit = factory.Services.CreateAsyncScope();
        var autoPlay = circuit.ServiceProvider.GetRequiredService<AutoPlayService>();
        Assert.Equal(30, (await autoPlay.GetSettingsAsync()).VolumeLevel);

        await using (var request = factory.Services.CreateAsyncScope())
        {
            var db = request.ServiceProvider.GetRequiredService<MusicContext>();
            await db.AutoPlaySettings.ExecuteUpdateAsync(u => u.SetProperty(s => s.VolumeLevel, 55));
        }

        Assert.Equal(55, (await autoPlay.GetSettingsAsync()).VolumeLevel);
    }
}
