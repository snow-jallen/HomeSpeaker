using HomeSpeaker.Server2.Models;
using HomeSpeaker.Server2.Services.Anchors;
using HomeSpeaker.Server2.Services.Photos;
using HomeSpeaker.Shared.Anchors;
using HomeSpeaker.Shared.BloodSugar;
using HomeSpeaker.Shared.Forecast;
using HomeSpeaker.Shared.Temperature;
using SharedPlayerStatus = HomeSpeaker.Shared.PlayerStatus;

namespace HomeSpeaker.Server2.Services.Dashboard;

/// <summary>
/// One per Blazor circuit: the live data behind the ambient overlay, the night clock, the mini player and the Home
/// page, so they share one set of timers instead of each polling on its own. Player status comes from the singleton
/// <see cref="PlayerStateService"/> (kept fresh by the one <see cref="PlayerStatePoller"/>), so a circuit only
/// listens; its own timer is for health data (glucose, climate, forecast, anchors).
/// <see cref="DashboardCircuitHandler"/> pauses it while the browser is disconnected.
/// </summary>
public sealed class DashboardState : IDisposable
{
    private static readonly TimeSpan healthInterval = TimeSpan.FromSeconds(60);

    private readonly HomeSpeakerService homeSpeaker;
    private readonly PlayerStateService playerState;
    private readonly PlayerStatePoller? poller;
    private readonly IBloodSugarService bloodSugarService;
    private readonly ITemperatureService temperatureService;
    private readonly IForecastService forecastService;
    private readonly PhotoLibrary photoLibrary;
    private readonly IServiceScopeFactory scopeFactory;
    private readonly AnchorChangeNotifier anchorChanges;
    private readonly TimeProvider timeProvider;
    private readonly ILogger<DashboardState> logger;
    private readonly CancellationTokenSource lifetime = new();
    private readonly Lock lifecycleGate = new();
    private int healthRefreshing;
    private Timer? healthTimer;
    private bool started;
    private bool listening;
    private volatile bool paused;
    private volatile bool disposed;
    private long lastHealthRefreshTicks = DateTimeOffset.MinValue.UtcTicks;
    private volatile StationImage? stationImage;
    private volatile AnchorBoardDto? anchorBoard;

    private sealed record StationImage(string? Key, string? Url);

    public DashboardState(
        HomeSpeakerService homeSpeaker,
        PlayerStateService playerState,
        IBloodSugarService bloodSugarService,
        ITemperatureService temperatureService,
        IForecastService forecastService,
        IConfiguration configuration,
        PhotoLibrary photoLibrary,
        IServiceScopeFactory scopeFactory,
        AnchorChangeNotifier anchorChanges,
        ILogger<DashboardState> logger,
        TimeProvider timeProvider,
        PlayerStatePoller? poller = null)
    {
        this.homeSpeaker = homeSpeaker;
        this.playerState = playerState;
        this.poller = poller;
        this.bloodSugarService = bloodSugarService;
        this.temperatureService = temperatureService;
        this.forecastService = forecastService;
        this.photoLibrary = photoLibrary;
        this.scopeFactory = scopeFactory;
        this.anchorChanges = anchorChanges;
        this.timeProvider = timeProvider;
        this.logger = logger;
        BloodSugarEnabled = FeatureFlags.BloodSugarEnabled(configuration);
        TemperatureEnabled = FeatureFlags.TemperatureEnabled(configuration);
        ForecastEnabled = FeatureFlags.ForecastEnabled(configuration);
        AnchorsEnabled = FeatureFlags.AnchorsEnabled(configuration);
        TemperatureUnit = TemperatureDisplay.UnitFrom(configuration);
    }

    /// <summary>The unit temperatures are shown in (readings themselves are Fahrenheit).</summary>
    public TemperatureUnit TemperatureUnit { get; }

    /// <summary>Anything changed: the player or the health data. Components that show only one of them should use
    /// <see cref="PlayerChanged"/> or <see cref="HealthChanged"/> so they don't re-render for the other.</summary>
    public event Action? Changed;

    /// <summary>The player's status, repeat mode, volume, queue or station art changed.</summary>
    public event Action? PlayerChanged;

    /// <summary>Glucose, climate, forecast or anchors were refreshed.</summary>
    public event Action? HealthChanged;

    public SharedPlayerStatus? Status => playerState.Status;
    public bool RepeatMode => playerState.RepeatMode;
    public int Volume => playerState.Volume;
    public SongViewModel? UpNext => playerState.UpNext;

    /// <summary>
    /// The playing station's uploaded art, or null when nothing matches (the UI then generates a tile). It is only
    /// returned while it was resolved for the station that <see cref="Status"/> currently describes, so a card
    /// never pairs one station's name with another's image, even when another circuit changed the status.
    /// </summary>
    public string? StationImageUrl => stationImage is { } resolved && string.Equals(resolved.Key, StationKey(Status), StringComparison.Ordinal)
        ? resolved.Url
        : null;
    public BloodSugarStatus? BloodSugar { get; private set; }
    public TemperatureStatus? Temperature { get; private set; }
    public ForecastStatus? Forecast { get; private set; }

    /// <summary>Everyone's anchors for today (one cell each), in board order; empty when there are no people.</summary>
    public IReadOnlyList<AnchorPersonDto> Anchors => anchorBoard?.People ?? [];

    /// <summary>The anchor home's today, as the last board said; the day a tap on the Home page ticks.</summary>
    public DateOnly AnchorsToday => anchorBoard?.Today ?? default;
    public bool BloodSugarEnabled { get; }
    public bool TemperatureEnabled { get; }
    public bool ForecastEnabled { get; }
    public bool AnchorsEnabled { get; }
    public bool PhotosEnabled => photoLibrary.Count > 0;
    public GlucoseTone GlucoseTone => GlucoseToneMap.From(BloodSugar?.CurrentReading?.Sgv);

    /// <summary>True while the browser is disconnected (see <see cref="Pause"/>).</summary>
    public bool IsPaused => paused;

    public async Task StartAsync()
    {
        bool alreadyStarted;
        lock (lifecycleGate)
        {
            if (disposed)
            {
                return;
            }

            alreadyStarted = started;
            if (!started)
            {
                started = true;
                anchorChanges.Changed += onAnchorsChanged;
                if (!paused)
                {
                    startListeningLocked();
                }
            }
        }

        if (alreadyStarted)
        {
            // A page visited later in the same circuit: anchors may have just been ticked off elsewhere, so
            // refresh them now rather than waiting for the next health tick. The timers are already running.
            await refreshAnchorsAsync();
            raiseHealthChanged("anchor refresh");
            return;
        }

        await Task.WhenAll(RefreshStatusAsync(), refreshHealthAsync());

        // Dispose may have run during the awaits above; it takes the same lock, so either it already
        // ran (we skip creating timers) or it will run after the timers exist and dispose them.
        lock (lifecycleGate)
        {
            if (disposed)
            {
                return;
            }

            var period = paused ? Timeout.InfiniteTimeSpan : healthInterval;
            healthTimer = new Timer(state => _ = refreshHealthAsync(), null, period, period);
        }
    }

    /// <summary>The browser lost its connection: stop the timer and stop listening, so a waiting circuit costs nothing.</summary>
    public void Pause()
    {
        lock (lifecycleGate)
        {
            if (disposed || paused)
            {
                return;
            }

            paused = true;
            healthTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            stopListeningLocked();
        }
    }

    /// <summary>The browser is back: listen again, and catch up on anything that changed meanwhile.</summary>
    public async Task ResumeAsync()
    {
        bool catchUpHealth;
        lock (lifecycleGate)
        {
            if (disposed || !paused)
            {
                return;
            }

            paused = false;
            if (!started)
            {
                return;
            }

            startListeningLocked();
            var sinceHealth = timeProvider.GetUtcNow() - new DateTimeOffset(Interlocked.Read(ref lastHealthRefreshTicks), TimeSpan.Zero);
            catchUpHealth = sinceHealth >= healthInterval;
            healthTimer?.Change(catchUpHealth ? healthInterval : healthInterval - sinceHealth, healthInterval);
        }

        await RefreshStatusAsync();
        raisePlayerChanged();
        if (catchUpHealth)
        {
            await refreshHealthAsync();
        }
    }

    /// <summary>Re-reads the player now (e.g. right after this page changed something) and publishes any change.</summary>
    public async Task RefreshStatusAsync()
    {
        if (disposed)
        {
            return;
        }

        try
        {
            if (poller is not null)
            {
                await poller.RefreshAsync(lifetime.Token);
            }
            else
            {
                // No poller registered (a host without the hosted services): read the player directly.
                var status = await homeSpeaker.GetStatusAsync();
                playerState.UpdateStatus(status);
                playerState.UpdateRepeatMode(await homeSpeaker.GetRepeatModeAsync());
                playerState.UpdateVolume(status.Volume);
            }

            if (!disposed && !string.Equals(stationImage?.Key, StationKey(Status), StringComparison.Ordinal))
            {
                await resolveForCurrentStatusAsync();
            }
        }
        catch (Exception ex) when (disposed)
        {
            logger.LogDebug(ex, "Dashboard status refresh abandoned: the circuit ended");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Dashboard status refresh failed");
        }
    }

    public void Dispose()
    {
        lock (lifecycleGate)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            stopListeningLocked();
            anchorChanges.Changed -= onAnchorsChanged;
            healthTimer?.Dispose();
            healthTimer = null;
        }

        lifetime.Cancel();
        lifetime.Dispose();
    }

    private void startListeningLocked()
    {
        if (listening)
        {
            return;
        }

        listening = true;
        playerState.StateChanged += onPlayerStateChanged;
        playerState.QueueChanged += onQueueChanged;
        poller?.RequestRefresh();
    }

    private void stopListeningLocked()
    {
        if (!listening)
        {
            return;
        }

        listening = false;
        playerState.StateChanged -= onPlayerStateChanged;
        playerState.QueueChanged -= onQueueChanged;
    }

    private CancellationToken lifetimeToken()
    {
        try
        {
            return lifetime.Token;
        }
        catch (ObjectDisposedException)
        {
            return new CancellationToken(canceled: true);
        }
    }

    private async Task refreshHealthAsync()
    {
        // Single flight: a hung Govee or Nightscout call must not stack another refresh every minute.
        if (disposed || paused || Interlocked.CompareExchange(ref healthRefreshing, 1, 0) != 0)
        {
            return;
        }

        try
        {
            var token = lifetimeToken();
            if (BloodSugarEnabled)
            {
                BloodSugar = await tryGetAsync(() => bloodSugarService.GetBloodSugarStatusAsync(token), "blood sugar") ?? BloodSugar;
            }

            if (TemperatureEnabled)
            {
                Temperature = await tryGetAsync(() => temperatureService.GetTemperatureStatusAsync(token), "temperature") ?? Temperature;
            }

            if (ForecastEnabled)
            {
                Forecast = ForecastMerge.Latest(Forecast, await tryGetAsync(() => forecastService.GetForecastStatusAsync(token), "forecast"));
            }

            await refreshAnchorsAsync();
            Interlocked.Exchange(ref lastHealthRefreshTicks, timeProvider.GetUtcNow().UtcTicks);
            raiseHealthChanged("health refresh");
        }
        finally
        {
            Volatile.Write(ref healthRefreshing, 0);
        }
    }

    private async Task refreshAnchorsAsync()
    {
        if (disposed || !AnchorsEnabled)
        {
            return;
        }

        // The circuit's own scoped DbContext may be mid-query for the page, and a DbContext is single-threaded,
        // so this reads through a scope of its own.
        var board = await tryGetAsync(async () =>
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<IAnchorStore>().GetBoardAsync(cancellationToken: lifetimeToken());
        }, "anchors");
        if (board is not null)
        {
            // One write, so a render never sees one board's people with another board's day.
            anchorBoard = board;
        }
    }

    /// <summary>Marks one of today's anchors done or not done, then refreshes the anchors so every card shows the change.</summary>
    public async Task<AnchorResult> SetAnchorDoneAsync(AnchorDto anchor, bool done)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        AnchorResult result;
        try
        {
            // Its own scope, like refreshAnchorsAsync, so it never shares the page's DbContext.
            await using var scope = scopeFactory.CreateAsyncScope();
            result = await scope.ServiceProvider.GetRequiredService<IAnchorStore>()
                .SetDoneAsync(anchor.Id, AnchorsToday, new AnchorLogRequest(done, DateTimeOffset.UtcNow), lifetimeToken());
        }
        catch (Exception ex) when (ex is AnchorSourceUnavailableException or HttpRequestException or TaskCanceledException
            or Microsoft.EntityFrameworkCore.DbUpdateException or System.Data.Common.DbException or InvalidOperationException)
        {
            // A failed tap must not escape into the event handler: that would end the kiosk's circuit.
            logger.LogWarning(ex, "Couldn't update anchor {AnchorId} from the Home page", anchor.Id);
            return AnchorResult.Unavailable;
        }

        await refreshAnchorsAsync();
        raiseHealthChanged("anchor toggled");
        return result;
    }

    private void onAnchorsChanged() => _ = refreshAnchorsAfterChangeAsync();

    private async Task refreshAnchorsAfterChangeAsync()
    {
        if (paused)
        {
            return;
        }

        await refreshAnchorsAsync();
        raiseHealthChanged("anchors changed");
    }

    private void raiseHealthChanged(string after)
    {
        raise(HealthChanged, after);
        raise(Changed, after);
    }

    private void raisePlayerChanged()
    {
        raise(PlayerChanged, "player change");
        raise(Changed, "player change");
    }

    private void raise(Action? handlers, string after)
    {
        if (disposed || handlers is null)
        {
            return;
        }

        try
        {
            handlers();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Dashboard subscriber threw after {After}", after);
        }
    }

    private async Task<T?> tryGetAsync<T>(Func<Task<T>> fetch, string what)
        where T : class
    {
        if (disposed)
        {
            return null;
        }

        try
        {
            return await fetch();
        }
        catch (Exception ex) when (disposed)
        {
            // The circuit's scope went away mid-call (an ObjectDisposedException from a scoped service): not news.
            logger.LogDebug(ex, "Dashboard {What} refresh abandoned: the circuit ended", what);
            return null;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Dashboard {What} refresh failed", what);
            return null;
        }
    }

    private void onQueueChanged() => raisePlayerChanged();

    private void onPlayerStateChanged()
    {
        if (disposed)
        {
            return;
        }

        // Another circuit (or the queue page) may have published a different station. Until its art is resolved,
        // StationImageUrl is null, so the card shows the new name over its generated tile, never the old art.
        if (!string.Equals(stationImage?.Key, StationKey(Status), StringComparison.Ordinal))
        {
            _ = resolveForCurrentStatusAsync();
        }

        raisePlayerChanged();
    }

    private async Task resolveForCurrentStatusAsync()
    {
        try
        {
            var status = Status;
            var resolved = await resolveStationImageAsync(status);
            if (disposed || !string.Equals(resolved.Key, StationKey(Status), StringComparison.Ordinal))
            {
                return;
            }

            var changed = !Equals(stationImage, resolved);
            stationImage = resolved;
            if (changed)
            {
                raisePlayerChanged();
            }
        }
        catch (Exception ex) when (disposed)
        {
            logger.LogDebug(ex, "Dashboard station image refresh abandoned: the circuit ended");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Dashboard station image refresh failed");
        }
    }

    private async Task<StationImage> resolveStationImageAsync(SharedPlayerStatus? status) =>
        new(StationKey(status), status is { IsStream: true }
            ? await homeSpeaker.GetStationImageUrlAsync(status.CurrentSong?.Path, status.StreamName)
            : null);

    /// <summary>
    /// Identifies the station a status describes (its stream URL and name), or null when it is not a stream.
    /// <see cref="StationImageUrl"/> is only shown while its key equals the current status' key.
    /// </summary>
    public static string? StationKey(SharedPlayerStatus? status) =>
        status is { IsStream: true } ? string.Concat(status.CurrentSong?.Path, "|", status.StreamName) : null;
}
