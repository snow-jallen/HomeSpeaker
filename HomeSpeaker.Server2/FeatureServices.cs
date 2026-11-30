using System.Net;
using HomeSpeaker.Server2.Services;
using HomeSpeaker.Server2.Services.Anchors;
using HomeSpeaker.Server2.Services.BleTemperature;
using Microsoft.Extensions.Http.Resilience;

namespace HomeSpeaker.Server2;

/// <summary>
/// Services and workers of the optional feature modules (temperature, blood sugar, forecast, anchors, push alerts).
/// Everything is registered whatever the configuration says: each worker checks its feature flag on every pass and
/// the endpoints are gated per request (<see cref="FeatureModules"/>), so switching a feature in settings needs no
/// restart.
/// </summary>
public static class FeatureServices
{
    /// <summary>Bounds every widget call, retries included: a slow API must not hold a page or the alert worker.</summary>
    public static readonly TimeSpan WidgetRequestTimeout = TimeSpan.FromSeconds(15);

    /// <summary>One try; leaves room in <see cref="WidgetRequestTimeout"/> for a retry after a quick failure.</summary>
    private static readonly TimeSpan widgetAttemptTimeout = TimeSpan.FromSeconds(8);

    public static IServiceCollection AddFeatureModules(this IServiceCollection services)
    {
        // Anchors: the poller and feed sender idle unless anchors are on (and remote, or with a feed).
        services.AddHostedService<RemoteAnchorPoller>();
        services.AddHostedService<AnchorFeedSender>();

        // Push alerts: idle unless push and a monitor are configured.
        services.AddHostedService<HealthAlertWorker>();

        // Temperature: Govee cloud or Bluetooth, chosen per call by TemperatureServiceSelector.
        // Govee counts every call against a daily quota, so its rate-limit answers (429) are not retried.
        services.AddHttpClient<TemperatureService>()
            .AddWidgetResilience(retryRateLimited: false);
        services.AddScoped<BluetoothTemperatureService>();
        services.AddScoped<ITemperatureService, TemperatureServiceSelector>();
        services.AddSingleton<SensorReadingStore>();
        services.AddHttpClient(BluetoothTemperatureService.HubClient, client => client.Timeout = TimeSpan.FromSeconds(5));

        // Every speaker scans while Temperature:Source is bluetooth; the hub also takes what the others send
        // (POST /api/temperature/readings). The worker checks the source on every cycle.
        services.AddSingleton<IBleScanner, BlueZScanner>();
        services.AddSingleton<HubReadingSender>();
        services.AddSingleton(sp => new BleScanCycle(
            sp.GetRequiredService<IBleScanner>(),
            sp.GetRequiredService<SensorReadingStore>(),
            sp.GetRequiredService<HubReadingSender>(),
            sp.GetRequiredService<IConfiguration>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<BleScanCycle>>(),
            reporter: TemperatureSource.Reporter(
                File.Exists(TemperatureSource.HostHostnamePath) ? File.ReadAllText(TemperatureSource.HostHostnamePath) : null,
                Environment.MachineName)));
        services.AddHostedService<BleTemperatureWorker>();

        services.AddHttpClient<BloodSugarService>()
            .AddWidgetResilience();
        services.AddScoped<IBloodSugarService>(sp => sp.GetRequiredService<BloodSugarService>());
        services.AddHttpClient<ForecastService>()
            .AddWidgetResilience();
        services.AddScoped<IForecastService>(sp => sp.GetRequiredService<ForecastService>());
        return services;
    }

    /// <summary>
    /// The standard resilience pipeline, bounded to <see cref="WidgetRequestTimeout"/> in total, retrying only GET, HEAD
    /// and the other safe methods (Govee's state lookup is a POST and costs quota). The pipeline's timeouts replace
    /// <see cref="HttpClient.Timeout"/>, which the handler sets to infinite.
    /// </summary>
    public static IHttpClientBuilder AddWidgetResilience(this IHttpClientBuilder builder, bool retryRateLimited = true)
    {
        builder.AddStandardResilienceHandler(options =>
        {
            options.TotalRequestTimeout.Timeout = WidgetRequestTimeout;
            options.AttemptTimeout.Timeout = widgetAttemptTimeout;
            options.Retry.MaxRetryAttempts = 2;
            options.Retry.Delay = TimeSpan.FromSeconds(1);
            if (!retryRateLimited)
            {
                var standard = options.Retry.ShouldHandle;
                options.Retry.ShouldHandle = async args =>
                    args.Outcome.Result?.StatusCode != HttpStatusCode.TooManyRequests && await standard(args);
            }

            // Wraps ShouldHandle as it stands, so it must come after the line above.
            options.Retry.DisableForUnsafeHttpMethods();
        });
        return builder;
    }
}
