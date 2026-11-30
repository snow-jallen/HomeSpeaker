using Microsoft.Extensions.Options;

namespace HomeSpeaker.Server2.Services.Photos;

public sealed class PhotoSyncWorker(
    IServiceScopeFactory scopeFactory,
    PhotoSyncTrigger trigger,
    IOptions<ImmichOptions> options,
    IPhotoSource source,
    ILogger<PhotoSyncWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        TimeSpan interval;
        try
        {
            if (!source.IsConfigured)
            {
                logger.LogInformation("No photo source is configured (Immich settings, or a photos folder); the photo slideshow is disabled");
                return;
            }

            interval = TimeSpan.FromMinutes(Math.Max(1, options.Value.SyncIntervalMinutes));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // An exception out of ExecuteAsync stops the whole app; bad photo settings should only stop the slideshow.
            logger.LogError(ex, "Photo sync is disabled: the photo settings could not be read");
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<PhotoSyncer>().SyncAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Photo sync failed unexpectedly");
            }

            try
            {
                await trigger.WaitAsync(interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
