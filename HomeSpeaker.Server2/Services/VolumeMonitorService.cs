namespace HomeSpeaker.Server2.Services;

/// <summary>
/// Notices volume changes made outside the app (the physical knob, AirPlay) and publishes them. Its poll
/// is what keeps the player's cached volume fresh: <see cref="LinuxSoxMusicPlayer"/> runs amixer at most
/// every couple of seconds no matter how many clients ask, so this is the one steady reader.
/// </summary>
public class VolumeMonitorService : BackgroundService
{
    private static readonly TimeSpan pollInterval = TimeSpan.FromSeconds(2);

    private readonly IMusicPlayer musicPlayer;
    private readonly PlayerStateService playerStateService;
    private readonly ILogger<VolumeMonitorService> logger;

    public VolumeMonitorService(IMusicPlayer musicPlayer, PlayerStateService playerStateService, ILogger<VolumeMonitorService> logger)
    {
        this.musicPlayer = musicPlayer;
        this.playerStateService = playerStateService;
        this.logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // Compare against the shared state rather than a private baseline so a
                // volume set through REST/the facade (which update PlayerStateService
                // directly) doesn't leave this monitor with a stale notion of "current"
                // that suppresses or duplicates the next broadcast.
                var currentVolume = await musicPlayer.GetVolume();
                if (currentVolume != playerStateService.Volume)
                {
                    logger.LogDebug("Volume changed: {OldVolume} -> {NewVolume}", playerStateService.Volume, currentVolume);
                    playerStateService.UpdateVolume(currentVolume);
                }
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Error polling volume");
            }

            try
            {
                await Task.Delay(pollInterval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
