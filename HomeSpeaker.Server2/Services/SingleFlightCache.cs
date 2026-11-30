using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Caching.Memory;

namespace HomeSpeaker.Server2.Services;

/// <summary>
/// Cache-aside for the dashboard widgets with one fetch at a time per key. When several circuits (kiosk, phones, the
/// alert worker) miss together, one of them fetches and the others wait for its answer instead of each calling the
/// API, which matters for Govee's daily request quota and for a Pi on Wi-Fi.
/// </summary>
public static class SingleFlightCache
{
    // One gate per cache instance and key. Keyed by the cache so tests with their own MemoryCache never share gates.
    private static readonly ConditionalWeakTable<IMemoryCache, ConcurrentDictionary<string, SemaphoreSlim>> gates = new();

    /// <summary>
    /// Returns the cached value for <paramref name="key"/> while <paramref name="isFresh"/> (default: always) says so;
    /// otherwise runs <paramref name="fetch"/> once for every concurrent caller and caches its result for
    /// <paramref name="cacheFor"/> of it (zero or less: not cached, so the next caller fetches again).
    /// </summary>
    public static async Task<T> GetOrFetchAsync<T>(
        this IMemoryCache cache,
        string key,
        Func<CancellationToken, Task<T>> fetch,
        Func<T, TimeSpan> cacheFor,
        Func<T, bool>? isFresh = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(fetch);
        ArgumentNullException.ThrowIfNull(cacheFor);

        if (tryGetFresh(cache, key, isFresh, out var cached))
        {
            return cached;
        }

        var gate = gates.GetValue(cache, _ => new ConcurrentDictionary<string, SemaphoreSlim>(StringComparer.Ordinal))
            .GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            // Whoever held the gate may have just fetched it.
            if (tryGetFresh(cache, key, isFresh, out cached))
            {
                return cached;
            }

            var value = await fetch(cancellationToken);
            var lifetime = cacheFor(value);
            if (lifetime > TimeSpan.Zero)
            {
                cache.Set(key, value, lifetime);
            }

            return value;
        }
        finally
        {
            gate.Release();
        }
    }

    private static bool tryGetFresh<T>(IMemoryCache cache, string key, Func<T, bool>? isFresh, out T value)
    {
        if (cache.TryGetValue(key, out T? found) && found is not null && (isFresh is null || isFresh(found)))
        {
            value = found;
            return true;
        }

        value = default!;
        return false;
    }
}
