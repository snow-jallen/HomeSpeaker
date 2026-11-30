namespace HomeSpeaker.Server2.Services;

/// <summary>
/// The single source of <see cref="PlayerStateService"/>: while any circuit listens it re-reads the player every
/// <see cref="RefreshInterval"/> (progress moves on) and shortly after every <see cref="IMusicPlayer.PlayerEvent"/>,
/// so a change from a phone, the watch, Siri or Autoplay reaches every open page. With no listeners it idles.
/// One poller for the whole process replaces a timer per circuit that each wrote the shared state (and so made
/// every circuit re-render every other circuit's poll).
/// </summary>
public sealed class PlayerStatePoller : BackgroundService
{
    public static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(5);

    // Player actions raise several events back to back (stop, clear, play, queue x N); one refresh after they
    // settle captures the end state.
    private static readonly TimeSpan eventDebounce = TimeSpan.FromMilliseconds(250);

    private readonly IMusicPlayer musicPlayer;
    private readonly PlayerStateService playerState;
    private readonly TimeProvider timeProvider;
    private readonly ILogger<PlayerStatePoller> logger;
    private readonly SemaphoreSlim refreshGate = new(1, 1);
    private TaskCompletionSource wakeSignal = newWakeSignal();
    private int consecutiveFailures;

    public PlayerStatePoller(IMusicPlayer musicPlayer, PlayerStateService playerState, TimeProvider timeProvider, ILogger<PlayerStatePoller> logger)
    {
        this.musicPlayer = musicPlayer;
        this.playerState = playerState;
        this.timeProvider = timeProvider;
        this.logger = logger;
    }

    /// <summary>Asks for a refresh soon (after the debounce), e.g. when a new circuit starts listening.</summary>
    public void RequestRefresh() => Volatile.Read(ref wakeSignal).TrySetResult();

    /// <summary>Reads the player now and publishes any change. Concurrent callers wait for one another.</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        await refreshGate.WaitAsync(cancellationToken);
        try
        {
            var status = await PlayerStatusReader.ReadAsync(musicPlayer);
            var queue = musicPlayer.SongQueue.ToList();
            playerState.UpdateQueue(queue);
            playerState.UpdateRepeatMode(musicPlayer.RepeatMode);
            playerState.UpdateVolume(status.Volume);
            playerState.UpdateStatus(status);
            consecutiveFailures = 0;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // This runs every few seconds, so only the first failure of a streak is worth a warning.
            if (++consecutiveFailures == 1)
            {
                logger.LogWarning(ex, "Failed to refresh the player state");
            }
            else
            {
                logger.LogDebug(ex, "Player state refresh still failing ({Failures} in a row)", consecutiveFailures);
            }
        }
        finally
        {
            refreshGate.Release();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        musicPlayer.PlayerEvent += onPlayerEvent;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                if (playerState.HasListeners)
                {
                    await RefreshAsync(stoppingToken);
                }

                var signal = Volatile.Read(ref wakeSignal).Task;
                var completed = await Task.WhenAny(signal, Task.Delay(RefreshInterval, timeProvider, stoppingToken));
                if (completed == signal)
                {
                    Interlocked.Exchange(ref wakeSignal, newWakeSignal());
                    await Task.Delay(eventDebounce, timeProvider, stoppingToken);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
        finally
        {
            musicPlayer.PlayerEvent -= onPlayerEvent;
        }
    }

    public override void Dispose()
    {
        refreshGate.Dispose();
        base.Dispose();
    }

    private void onPlayerEvent(object? sender, string message) => RequestRefresh();

    private static TaskCompletionSource newWakeSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
