using Microsoft.Extensions.Options;

namespace HomeSpeaker.Server2.Services;

/// <summary>
/// Periodically polls the temperature and blood-sugar monitors and sends APNs alerts when
/// their state warrants it. This is the single source of proactive push notifications — the
/// Blazor components and REST endpoints only read status now, they no longer trigger sends.
/// Always registered: each poll checks whether push and each monitor are on, so a feature
/// switched on in settings starts alerting without a restart.
/// </summary>
public sealed class HealthAlertWorker : BackgroundService
{
    private readonly IServiceScopeFactory scopeFactory;
    private readonly IConfiguration configuration;
    private readonly IOptionsMonitor<PushNotificationOptions> options;
    private readonly ILogger<HealthAlertWorker> logger;

    public HealthAlertWorker(
        IServiceScopeFactory scopeFactory,
        IConfiguration configuration,
        IOptionsMonitor<PushNotificationOptions> options,
        ILogger<HealthAlertWorker> logger)
    {
        this.scopeFactory = scopeFactory;
        this.configuration = configuration;
        this.options = options;
        this.logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = pollInterval();
        logger.LogInformation("HealthAlertWorker started; evaluating health alerts every {Seconds}s while push notifications are configured.", interval.TotalSeconds);

        using var timer = new PeriodicTimer(interval);
        do
        {
            try
            {
                await pollOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "HealthAlertWorker poll failed.");
            }
        }
        while (await waitForNextTickAsync(timer, stoppingToken));
    }

    private TimeSpan pollInterval()
    {
        try
        {
            return TimeSpan.FromSeconds(Math.Max(30, options.CurrentValue.PollIntervalSeconds));
        }
        catch (InvalidOperationException ex)
        {
            // A setting that doesn't bind (e.g. a non-number) must not stop the app.
            logger.LogWarning(ex, "PushNotifications settings are invalid; polling every 120 s.");
            return TimeSpan.FromSeconds(120);
        }
    }

    private static async Task<bool> waitForNextTickAsync(PeriodicTimer timer, CancellationToken stoppingToken)
    {
        try
        {
            return await timer.WaitForNextTickAsync(stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private async Task pollOnceAsync(CancellationToken cancellationToken)
    {
        if (!FeatureFlags.PushEnabled(configuration) || !options.CurrentValue.CanSend)
        {
            return;
        }

        var temperature = temperatureConfigured();
        var bloodSugar = bloodSugarConfigured();
        if (!temperature && !bloodSugar)
        {
            return;
        }

        await using var scope = scopeFactory.CreateAsyncScope();
        var pushNotificationService = scope.ServiceProvider.GetRequiredService<PushNotificationService>();

        if (temperature)
        {
            try
            {
                var temperatureService = scope.ServiceProvider.GetRequiredService<ITemperatureService>();
                var status = await temperatureService.GetTemperatureStatusAsync(cancellationToken);
                await pushNotificationService.NotifyTemperatureStatusAsync(status, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Failed to evaluate temperature alerts.");
            }
        }

        if (bloodSugar)
        {
            try
            {
                var bloodSugarService = scope.ServiceProvider.GetRequiredService<IBloodSugarService>();
                var status = await bloodSugarService.GetBloodSugarStatusAsync(cancellationToken);
                await pushNotificationService.NotifyBloodSugarStatusAsync(status, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Failed to evaluate blood sugar alerts.");
            }
        }
    }

    private bool temperatureConfigured() =>
        FeatureFlags.TemperatureEnabled(configuration) &&
        (BleTemperature.TemperatureSource.IsBluetooth(configuration) || !string.IsNullOrWhiteSpace(configuration["Temperature:ApiKey"]));

    private bool bloodSugarConfigured() =>
        FeatureFlags.BloodSugarEnabled(configuration);
}
