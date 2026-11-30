using HomeSpeaker.Server2.Player;

namespace HomeSpeaker.Server2.Tests.Player;

public class VolumeCacheTests
{
    private static readonly TimeSpan maxAge = TimeSpan.FromSeconds(2);

    private readonly TimerTimeProvider time = new();
    private int reads;
    private int? hardware = 40;

    [Fact]
    public async Task ManyReadsWithinMaxAge_ReadTheHardwareOnce()
    {
        var cache = create();

        for (var i = 0; i < 20; i++)
        {
            Assert.Equal(40, await cache.GetAsync());
        }

        Assert.Equal(1, reads);
    }

    [Fact]
    public async Task ReadAfterMaxAge_RefreshesFromTheHardware()
    {
        var cache = create();
        await cache.GetAsync();
        hardware = 70;

        time.Advance(maxAge);

        Assert.Equal(70, await cache.GetAsync());
        Assert.Equal(2, reads);
    }

    [Fact]
    public async Task ConcurrentReads_ShareOneRefresh()
    {
        var release = new TaskCompletionSource();
        var cache = new VolumeCache(time, maxAge, async () =>
        {
            Interlocked.Increment(ref reads);
            await release.Task;
            return 55;
        });

        var all = Enumerable.Range(0, 10).Select(_ => cache.GetAsync()).ToArray();
        release.SetResult();
        var results = await Task.WhenAll(all);

        Assert.All(results, r => Assert.Equal(55, r));
        Assert.Equal(1, reads);
    }

    [Fact]
    public async Task Set_IsReportedAtOnce()
    {
        var cache = create();
        await cache.GetAsync();

        cache.Set(90);

        Assert.Equal(90, await cache.GetAsync());
        Assert.Equal(1, reads);
    }

    [Fact]
    public async Task FailedRead_KeepsTheLastKnownLevel()
    {
        var cache = create();
        await cache.GetAsync();
        hardware = null;
        time.Advance(maxAge);

        Assert.Equal(40, await cache.GetAsync());

        // ...and doesn't hammer the hardware on every poll while it is failing.
        Assert.Equal(40, await cache.GetAsync());
        Assert.Equal(2, reads);
    }

    [Fact]
    public async Task SetDuringARead_WinsOverTheStaleReading()
    {
        var release = new TaskCompletionSource();
        var cache = new VolumeCache(time, maxAge, async () =>
        {
            await release.Task;
            return 10;
        });

        var read = cache.GetAsync();
        cache.Set(80);
        release.SetResult();
        await read;

        Assert.Equal(80, await cache.GetAsync());
    }

    private VolumeCache create() => new(time, maxAge, () =>
    {
        Interlocked.Increment(ref reads);
        return Task.FromResult(hardware);
    });
}
