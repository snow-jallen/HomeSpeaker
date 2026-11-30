using System.Globalization;
using HomeSpeaker.Shared.BloodSugar;
using Microsoft.Extensions.Caching.Memory;

namespace HomeSpeaker.Server2.Services;

/// <summary>
/// Blood sugar from NightScout, cached and fetched by one caller at a time. A failed fetch keeps showing the last
/// reading NightScout gave (marked stale, aged to now) instead of blanking the card, so a Wi-Fi blip neither hides the
/// number nor trips "data unavailable" alerts. Without any reading, <see cref="BloodSugarStatus.LastUpdated"/> is when
/// the readings went missing, which is what the alert worker measures an outage by.
/// </summary>
public sealed class BloodSugarService : IBloodSugarService
{
    private readonly HttpClient httpClient;
    private readonly ILogger<BloodSugarService> logger;
    private readonly IConfiguration configuration;
    private readonly IMemoryCache cache;
    private readonly TimeProvider timeProvider;

    /// <summary>Upper bound on entries for the 3-hour window: 180 at a 1-minute cadence, with headroom.</summary>
    private const int HistoryCountCap = 400;

    private static readonly TimeSpan historyWindow = TimeSpan.FromHours(3);

    /// <summary>A reading older than this is shown as stale.</summary>
    private static readonly TimeSpan staleAfter = TimeSpan.FromMinutes(15);

    /// <summary>How long a failed fetch, or an answer without a reading, is reused before NightScout is asked again.</summary>
    private static readonly TimeSpan retryAfterFailure = TimeSpan.FromSeconds(30);

    /// <summary>Upper bound on keeping an answer; <see cref="isFresh"/> replaces it sooner.</summary>
    private static readonly TimeSpan entryLifetime = TimeSpan.FromMinutes(5);

    public BloodSugarService(HttpClient httpClient, ILogger<BloodSugarService> logger, IConfiguration configuration, IMemoryCache cache, TimeProvider timeProvider)
    {
        this.httpClient = httpClient;
        this.logger = logger;
        this.configuration = configuration;
        this.cache = cache;
        this.timeProvider = timeProvider;
    }

    public async Task<BloodSugarStatus> GetBloodSugarStatusAsync(CancellationToken cancellationToken = default)
    {
        var nightscoutUrl = configuration["NIGHTSCOUT_URL"];
        if (string.IsNullOrEmpty(nightscoutUrl))
        {
            logger.LogDebug("NIGHTSCOUT_URL not configured");
            return new BloodSugarStatus
            {
                LastUpdated = timeProvider.GetUtcNow().UtcDateTime,
                IsStale = true,
                CurrentReading = null
            };
        }

        // Keyed by the URL so switching NightScout sites never shows the previous site's readings.
        var keys = new CacheKeys(nightscoutUrl);
        var fetched = await cache.GetOrFetchAsync(
            keys.Status,
            ct => fetchAsync(nightscoutUrl, keys, ct),
            _ => entryLifetime,
            isFresh,
            cancellationToken);

        if (logger.IsEnabled(LogLevel.Debug))
        {
            logger.LogDebug("Blood sugar status: {Sgv} mg/dL, {Count} recent readings, fetched at {FetchedAt:O}", fetched.Status.CurrentReading?.Sgv, fetched.Status.RecentReadings.Count, fetched.FetchedAt);
        }

        return fetched.Status;
    }

    /// <summary>
    /// Whether a cached answer is still good. A fresh reading is kept longer than one that is due to be replaced (the
    /// uploader sends one every few minutes); an answer without a reading, or from a failed fetch, only briefly.
    /// </summary>
    private bool isFresh(FetchedStatus fetched)
    {
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var cacheAge = utcNow - fetched.FetchedAt;
        if (fetched.Failed || fetched.Status.CurrentReading is null)
        {
            return cacheAge < retryAfterFailure;
        }

        var readingAge = utcNow - fetched.Status.CurrentReading.Date.ToUniversalTime();

        // If reading is very fresh (< 2 minutes), can cache longer
        if (readingAge.TotalMinutes < 2)
        {
            return cacheAge.TotalMinutes < 2;
        }

        // If reading is getting older (2-4 minutes), refresh more often
        if (readingAge.TotalMinutes < 4)
        {
            return cacheAge.TotalMinutes < 1;
        }

        // If reading is 4+ minutes old, refresh frequently (next update expected soon)
        return cacheAge.TotalSeconds < 30;
    }

    /// <summary>
    /// Keeps real glucose readings only (type "sgv" or untyped, and above zero) and orders them newest first,
    /// whatever order NightScout answered in.
    /// </summary>
    private static List<BloodSugarReading> selectReadings(IEnumerable<BloodSugarReading>? entries) =>
        (entries ?? [])
            .Where(e => e.Sgv > 0 && (string.IsNullOrEmpty(e.Type) || string.Equals(e.Type, "sgv", StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(e => e.Date)
            .ToList();

    private async Task<List<BloodSugarReading>> fetchEntriesAsync(string apiUrl, CancellationToken cancellationToken)
    {
        // The URL may carry a NightScout token, so it is not logged.
        logger.LogDebug("Fetching blood sugar entries from NightScout");
        var response = await httpClient.GetAsync(apiUrl, cancellationToken);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        return selectReadings(NightscoutEntryParser.Parse(json));
    }

    private async Task<FetchedStatus> fetchAsync(string nightscoutUrl, CacheKeys keys, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        List<BloodSugarReading> entries;
        try
        {
            // One request serves both the current reading and the trend line: everything in the last 3 hours,
            // whatever the uploader's cadence is.
            var since = new DateTimeOffset(now - historyWindow).ToUnixTimeMilliseconds();
            var baseUrl = $"{nightscoutUrl.TrimEnd('/')}/api/v1/entries.json";
            entries = await fetchEntriesAsync($"{baseUrl}?find[type]=sgv&find[date][$gte]={since.ToString(CultureInfo.InvariantCulture)}&count={HistoryCountCap}", cancellationToken);

            if (entries.Count == 0)
            {
                // Nothing in the window: the uploader may have been down for hours. Still show the last reading, as stale.
                entries = await fetchEntriesAsync($"{baseUrl}?find[type]=sgv&count=1", cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Warn once per outage; while it lasts, each retry logs at Debug only.
            if (cache.TryGetValue(keys.FailingSince, out DateTime _))
            {
                logger.LogDebug(ex, "NightScout is still unreachable");
            }
            else
            {
                cache.Set(keys.FailingSince, now, new MemoryCacheEntryOptions { Priority = CacheItemPriority.NeverRemove });
                logger.LogWarning(ex, "Failed to fetch blood sugar data from NightScout; showing the last reading until it answers");
            }

            return new FetchedStatus(lastGoodOrNothing(keys, now), now, Failed: true);
        }

        if (cache.TryGetValue(keys.FailingSince, out DateTime failingSince))
        {
            cache.Remove(keys.FailingSince);
            logger.LogInformation("NightScout answers again after {Minutes:F0} min", (now - failingSince).TotalMinutes);
        }

        if (entries.Count == 0)
        {
            logger.LogWarning("No blood sugar entries found");
            return new FetchedStatus(noReading(keys, now), now, Failed: false);
        }

        var latestReading = entries[0];
        var timeSinceReading = now - latestReading.Date.ToUniversalTime();
        var status = new BloodSugarStatus
        {
            CurrentReading = latestReading,
            RecentReadings = entries.Where(r => r.Date.ToUniversalTime() >= now - historyWindow).ToList(),
            LastUpdated = now,
            IsStale = timeSinceReading > staleAfter,
            TimeSinceLastReading = timeSinceReading
        };

        cache.Set(keys.LastGood, status, new MemoryCacheEntryOptions { Priority = CacheItemPriority.NeverRemove });
        cache.Remove(keys.UnavailableSince);
        return new FetchedStatus(status, now, Failed: false);
    }

    /// <summary>
    /// While NightScout can't be reached: the last reading it gave, marked stale and aged to now (its
    /// <see cref="BloodSugarStatus.LastUpdated"/> stays when NightScout last answered), or no reading at all.
    /// </summary>
    private BloodSugarStatus lastGoodOrNothing(CacheKeys keys, DateTime now)
    {
        if (!cache.TryGetValue(keys.LastGood, out BloodSugarStatus? last) || last?.CurrentReading is not { } reading)
        {
            return noReading(keys, now);
        }

        return new BloodSugarStatus
        {
            CurrentReading = reading,
            RecentReadings = last.RecentReadings.Where(r => r.Date.ToUniversalTime() >= now - historyWindow).ToList(),
            LastUpdated = last.LastUpdated,
            IsStale = true,
            TimeSinceLastReading = now - reading.Date.ToUniversalTime()
        };
    }

    /// <summary>No reading to show; <see cref="BloodSugarStatus.LastUpdated"/> is when the readings went missing.</summary>
    private BloodSugarStatus noReading(CacheKeys keys, DateTime now)
    {
        if (!cache.TryGetValue(keys.UnavailableSince, out DateTime since))
        {
            since = now;
            cache.Set(keys.UnavailableSince, since, new MemoryCacheEntryOptions { Priority = CacheItemPriority.NeverRemove });
        }

        return new BloodSugarStatus
        {
            LastUpdated = since,
            IsStale = true,
            CurrentReading = null
        };
    }

    /// <summary>
    /// Clears the cached answer. The last good reading and the outage clock survive, so a refresh during an outage
    /// still shows the last reading and doesn't restart the wait before a "data unavailable" alert.
    /// </summary>
    public void ClearCache()
    {
        cache.Remove(new CacheKeys(configuration["NIGHTSCOUT_URL"] ?? string.Empty).Status);
        logger.LogInformation("Blood sugar cache cleared");
    }

    public Task<bool> ClearCacheAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            ClearCache();
            return Task.FromResult(true);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to clear blood sugar cache");
            return Task.FromResult(false);
        }
    }

    /// <summary>
    /// Clears the cache and fetches fresh data
    /// </summary>
    public async Task<BloodSugarStatus> RefreshAsync(CancellationToken cancellationToken = default)
    {
        logger.LogInformation("Refreshing blood sugar data (clearing cache and fetching fresh data)");
        await ClearCacheAsync(cancellationToken);
        return await GetBloodSugarStatusAsync(cancellationToken);
    }

    private sealed record FetchedStatus(BloodSugarStatus Status, DateTime FetchedAt, bool Failed);

    private readonly record struct CacheKeys(string NightscoutUrl)
    {
        public string Status => "blood-sugar-status|" + NightscoutUrl;

        public string LastGood => "blood-sugar-last-good|" + NightscoutUrl;

        public string UnavailableSince => "blood-sugar-unavailable-since|" + NightscoutUrl;

        public string FailingSince => "blood-sugar-failing-since|" + NightscoutUrl;
    }
}
