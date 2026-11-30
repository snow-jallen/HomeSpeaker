using System.Text;
using System.Text.Json;
using HomeSpeaker.Shared.Temperature;
using Microsoft.Extensions.Caching.Memory;

namespace HomeSpeaker.Server2.Services;

/// <summary>
/// Room temperatures from the Govee cloud API. The base URL and API key are read on every request, so a settings
/// change applies without a restart. Status and diagnostics are cached and fetched by one caller at a time, because
/// every fetch costs one Govee call per sensor against the account's daily quota.
/// </summary>
public sealed class TemperatureService : ITemperatureService
{
    private readonly HttpClient httpClient;
    private readonly IConfiguration configuration;
    private readonly ILogger<TemperatureService> logger;
    private readonly IMemoryCache cache;
    private readonly TimeProvider timeProvider;

    private const string CacheKey = "temperature-status";
    private const string DiagnosticsCacheKey = "temperature-diagnostics";
    private const string ApiKeyHeader = "Govee-API-Key";
    private static readonly TimeSpan diagnosticsCacheExpiration = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan cacheExpiration = TimeSpan.FromMinutes(2);
    private static int missingApiKeyLogged;

    public TemperatureService(HttpClient httpClient, IConfiguration configuration, ILogger<TemperatureService> logger, IMemoryCache cache, TimeProvider timeProvider)
    {
        this.httpClient = httpClient;
        this.configuration = configuration;
        this.logger = logger;
        this.cache = cache;
        this.timeProvider = timeProvider;
    }

    public async Task<List<Device>> GetDevicesAsync(CancellationToken cancellationToken = default)
    {
        if (goveeRequest(HttpMethod.Get, "user/devices") is not { } request)
        {
            return [];
        }

        try
        {
            using (request)
            {
                logger.LogDebug("Fetching devices from Govee API...");
                using var response = await httpClient.SendAsync(request, cancellationToken);
                response.EnsureSuccessStatusCode();
                var json = await response.Content.ReadAsStringAsync(cancellationToken);
                logger.LogDebug("Received response from Govee API: {Response}", json);
                var data = JsonSerializer.Deserialize<DeviceResponse>(json);
                return data?.Data ?? [];
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogError(ex, "Failed to fetch devices from Govee API");
            // Return empty list if API is not available
            return [];
        }
    }

    /// <summary>A request to the Govee API with the key attached, or null (logged once) when the URL or key is missing.</summary>
    private HttpRequestMessage? goveeRequest(HttpMethod method, string relativePath)
    {
        var apiBaseUrl = configuration["Temperature:ApiBaseUrl"];
        var apiKey = configuration["Temperature:ApiKey"];
        if (string.IsNullOrEmpty(apiKey) ||
            string.IsNullOrEmpty(apiBaseUrl) ||
            !Uri.TryCreate(apiBaseUrl.EndsWith('/') ? apiBaseUrl : apiBaseUrl + "/", UriKind.Absolute, out var baseUri))
        {
            if (Interlocked.Exchange(ref missingApiKeyLogged, 1) == 0)
            {
                logger.LogWarning("Govee API URL or key not configured, so there are no Govee temperature readings. Set Temperature:ApiBaseUrl and Temperature:ApiKey to enable them.");
            }

            return null;
        }

        var request = new HttpRequestMessage(method, new Uri(baseUri, relativePath));
        request.Headers.Add(ApiKeyHeader, apiKey);
        return request;
    }

    private async Task<DeviceStatePayload?> getDeviceStateAsync(Device device, CancellationToken cancellationToken)
    {
        if (goveeRequest(HttpMethod.Post, "device/state") is not { } request)
        {
            return null;
        }

        try
        {
            using (request)
            {
                logger.LogDebug("Fetching state for device: {DeviceName} ({DeviceId})", device.DeviceName, device.DeviceId);
                var payload = new
                {
                    requestId = Guid.NewGuid().ToString(),
                    payload = new { sku = device.Sku, device = device.DeviceId }
                };
                request.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
                using var response = await httpClient.SendAsync(request, cancellationToken);
                response.EnsureSuccessStatusCode();
                var responseJson = await response.Content.ReadAsStringAsync(cancellationToken);
                return JsonSerializer.Deserialize<DeviceStateResponse>(responseJson)?.Payload;
            }
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(ex, "Failed to get state for device {DeviceName}", device.DeviceName);
            return null;
        }
    }

    public async Task<TemperatureStatus> GetTemperatureStatusAsync(CancellationToken cancellationToken = default)
    {
        var status = await cache.GetOrFetchAsync(
            CacheKey,
            async ct =>
            {
                logger.LogDebug("Temperature cache miss, fetching fresh data...");
                var fresh = await getTemperatureStatusInternalAsync(ct);
                fresh.LastCachedAt = timeProvider.GetUtcNow().UtcDateTime;
                return fresh;
            },
            _ => cacheExpiration,
            cancellationToken: cancellationToken);

        if (logger.IsEnabled(LogLevel.Debug))
        {
            logger.LogDebug("Temperature status: {TemperatureData}", JsonSerializer.Serialize(status));
        }

        return status;
    }

    /// <summary>
    /// Clears the temperature cache
    /// </summary>
    public void ClearCache()
    {
        cache.Remove(CacheKey);
        logger.LogInformation("Temperature cache cleared");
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
            logger.LogError(ex, "Failed to clear temperature cache");
            return Task.FromResult(false);
        }
    }

    /// <summary>
    /// Clears the cache and fetches fresh data
    /// </summary>
    public async Task<TemperatureStatus> RefreshAsync(CancellationToken cancellationToken = default)
    {
        logger.LogInformation("Refreshing temperature data (clearing cache and fetching fresh data)");
        await ClearCacheAsync(cancellationToken);
        return await GetTemperatureStatusAsync(cancellationToken);
    }

    /// <summary>
    /// What each matched sensor reports, plus the devices no room claimed. Never includes the API key or device ids.
    /// Cached briefly, because it costs one Govee call per sensor and the account has a request quota.
    /// </summary>
    public Task<SensorDiagnosticsReport> GetSensorDiagnosticsAsync(CancellationToken cancellationToken = default) =>
        cache.GetOrFetchAsync(DiagnosticsCacheKey, buildSensorDiagnosticsAsync, _ => diagnosticsCacheExpiration, cancellationToken: cancellationToken);

    private async Task<SensorDiagnosticsReport> buildSensorDiagnosticsAsync(CancellationToken cancellationToken)
    {
        var devices = await GetDevicesAsync(cancellationToken);
        var rooms = TemperatureDeviceMatcher.EffectiveRooms(devices, TemperatureRoomConfig.FromConfiguration(configuration).Rooms);
        var deviceMap = TemperatureDeviceMatcher.Match(devices, rooms);
        var report = new SensorDiagnosticsReport();
        foreach (var (room, _) in rooms)
        {
            if (deviceMap[room] is not { } device)
            {
                continue;
            }

            var state = await getDeviceStateAsync(device, cancellationToken);
            report.Sensors.Add(new SensorDiagnostic
            {
                Room = room,
                DeviceName = device.DeviceName,
                Sku = device.Sku,
                StateAvailable = state is not null,
                CapabilityInstances = state?.CapabilityInstances ?? [],
                BatteryPercent = state?.Battery,
            });
        }

        var claimed = deviceMap.Values.OfType<Device>().Select(d => d.DeviceId).ToHashSet(StringComparer.Ordinal);
        report.UnmatchedDevices.AddRange(devices
            .Where(d => !claimed.Contains(d.DeviceId))
            .Select(d => new UnmatchedDevice { Name = d.DeviceName, Sku = d.Sku }));

        return report;
    }

    private async Task<TemperatureStatus> getTemperatureStatusInternalAsync(CancellationToken cancellationToken = default)
    {
        var settings = TemperatureRoomConfig.FromConfiguration(configuration);
        var devices = await GetDevicesAsync(cancellationToken);

        var rooms = TemperatureDeviceMatcher.EffectiveRooms(devices, settings.Rooms);
        var deviceMap = TemperatureDeviceMatcher.Match(devices, rooms);

        // One state request per matched device gives both the temperature and (when reported) the battery.
        var readings = new List<RoomReading>();
        foreach (var (room, _) in rooms)
        {
            var device = deviceMap[room];
            var state = device is null ? null : await getDeviceStateAsync(device, cancellationToken);
            if (device is not null && state is not null && state.SensorTemperature is null)
            {
                logger.LogWarning("Temperature capability not found in state for device {DeviceName}", device.DeviceName);
            }

            readings.Add(new RoomReading { Name = room, Temperature = state?.SensorTemperature, BatteryPercent = state?.Battery });
        }

        return TemperatureStatusBuilder.Build(readings, settings, timeProvider.GetUtcNow().UtcDateTime);
    }
}
