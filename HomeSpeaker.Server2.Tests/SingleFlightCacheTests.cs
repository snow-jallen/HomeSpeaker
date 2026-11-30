using HomeSpeaker.Server2.Services;
using Microsoft.Extensions.Caching.Memory;

namespace HomeSpeaker.Server2.Tests;

public sealed class SingleFlightCacheTests
{
    [Fact]
    public async Task ConcurrentMisses_ShareOneFetch()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var release = new TaskCompletionSource();
        var fetches = 0;
        async Task<string> fetch(CancellationToken ct)
        {
            Interlocked.Increment(ref fetches);
            await release.Task.WaitAsync(ct);
            return "status";
        }

        var callers = Enumerable.Range(0, 8)
            .Select(_ => cache.GetOrFetchAsync("key", fetch, _ => TimeSpan.FromMinutes(1)))
            .ToList();
        release.SetResult();
        var results = await Task.WhenAll(callers);

        Assert.Equal(1, fetches);
        Assert.All(results, r => Assert.Equal("status", r));
    }

    [Fact]
    public async Task ZeroLifetime_IsNotCached()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var fetches = 0;

        for (var i = 0; i < 2; i++)
        {
            await cache.GetOrFetchAsync<string?>("key", _ => { fetches++; return Task.FromResult<string?>("hub down"); }, _ => TimeSpan.Zero);
        }

        Assert.Equal(2, fetches);
    }

    [Fact]
    public async Task StaleValue_PerIsFresh_IsFetchedAgain()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var fetches = 0;
        Task<string> fetch(CancellationToken _) => Task.FromResult("v" + Interlocked.Increment(ref fetches));

        var first = await cache.GetOrFetchAsync("key", fetch, _ => TimeSpan.FromMinutes(1), isFresh: v => v != "v1");
        var second = await cache.GetOrFetchAsync("key", fetch, _ => TimeSpan.FromMinutes(1), isFresh: v => v != "v1");
        var third = await cache.GetOrFetchAsync("key", fetch, _ => TimeSpan.FromMinutes(1), isFresh: v => v != "v1");

        Assert.Equal(["v1", "v2", "v2"], [first, second, third]);
    }

    [Fact]
    public async Task FailedFetch_LetsTheNextCallerTry()
    {
        using var cache = new MemoryCache(new MemoryCacheOptions());

        await Assert.ThrowsAsync<HttpRequestException>(() => cache.GetOrFetchAsync<string>("key", _ => throw new HttpRequestException("down"), _ => TimeSpan.FromMinutes(1)));
        var value = await cache.GetOrFetchAsync("key", _ => Task.FromResult("up"), _ => TimeSpan.FromMinutes(1));

        Assert.Equal("up", value);
    }
}
