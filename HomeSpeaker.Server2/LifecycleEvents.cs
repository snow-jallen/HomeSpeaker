using System.Text.Json;
using HomeSpeaker.Server2.Services.PlayingPlaylist;
using HomeSpeaker.Shared;

namespace HomeSpeaker.Server2;

/// <summary>
/// Remembers what was playing in <c>{MediaFolder}/lastState.json</c> and resumes it after a restart.
/// <list type="bullet">
/// <item>Starts the library's first scan in the background, and resumes (by song path) once it is done, so
/// startup isn't held up and renumbered songs can't resume the wrong file. A song that is gone is skipped.</item>
/// <item>Saves shortly after every playback change (<see cref="SaveDelay"/>), not only on a clean shutdown,
/// because Pis lose power; writes are atomic.</item>
/// <item>A corrupt file is moved aside to <c>lastState.json.corrupt</c> instead of failing startup (which used
/// to put the container into a restart loop).</item>
/// </list>
/// </summary>
public sealed class LifecycleEvents : IHostedService, IDisposable
{
    /// <summary>How long after a playback change the state is written (changes in between ride along).</summary>
    public static readonly TimeSpan SaveDelay = TimeSpan.FromSeconds(15);

    /// <summary>How long to wait for the first library scan before giving up on resuming.</summary>
    public static readonly TimeSpan LibraryWaitLimit = TimeSpan.FromMinutes(5);

    private readonly ILogger<LifecycleEvents> logger;
    private readonly IMusicPlayer player;
    private readonly IConfiguration config;
    private readonly TimeProvider timeProvider;
    private readonly PlayingPlaylistTracker playingPlaylist;
    private readonly Mp3Library library;
    private readonly CancellationTokenSource stoppingCts = new();
    private readonly Lock gate = new();
    private ITimer? saveTimer;
    private bool savePending;
    private bool saveEnabled;
    private bool stopped;

    public LifecycleEvents(ILogger<LifecycleEvents> logger, IMusicPlayer player, IConfiguration config, TimeProvider timeProvider, PlayingPlaylistTracker playingPlaylist, Mp3Library library)
    {
        this.logger = logger;
        this.playingPlaylist = playingPlaylist;
        this.player = player;
        this.config = config;
        this.timeProvider = timeProvider;
        this.library = library;

        if (!Path.Exists(config[ConfigKeys.MediaFolder]))
        {
            throw new MissingConfigException(ConfigKeys.MediaFolder);
        }
    }

    //write to media folder because that exists outside of the container
    public string LastStatePath => Path.Combine(config[ConfigKeys.MediaFolder]!, "lastState.json");

    /// <summary>Where a lastState.json that couldn't be read is moved.</summary>
    public string CorruptStatePath => LastStatePath + ".corrupt";

    /// <summary>Completes when the saved playback has been resumed (or there was nothing to resume).</summary>
    public Task Restored { get; private set; } = Task.CompletedTask;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        logger.LogInformation("Application started event raised!");

        // The first scan takes ~20 s on a Pi; run it in the background so Kestrel starts listening now.
        _ = library.StartLoading();
        player.PlayerEvent += onPlayerEvent;

        var saved = readSavedState();
        if (saved is null)
        {
            enableSaving();
        }
        else
        {
            Restored = Task.Run(() => restoreAsync(saved, stoppingCts.Token), CancellationToken.None);
        }

        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        logger.LogInformation("Application Stopping event raised!");
        player.PlayerEvent -= onPlayerEvent;
        await stoppingCts.CancelAsync();
        try
        {
            lock (gate)
            {
                var resumed = saveEnabled;
                stopped = true;
                saveTimer?.Dispose();
                saveTimer = null;

                // Still waiting to resume: leave the saved state alone for the next start.
                if (resumed)
                {
                    writeStateLocked();
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error saving application state during shutdown");
        }
        finally
        {
            // Ensure music player is properly disposed
            if (player is IDisposable disposablePlayer)
            {
                try
                {
                    disposablePlayer.Dispose();
                    logger.LogInformation("Music player disposed successfully");
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Error disposing music player");
                }
            }
        }
    }

    /// <summary>Writes the current playback state now (normally done <see cref="SaveDelay"/> after a change).</summary>
    public void SaveNow()
    {
        lock (gate)
        {
            if (stopped)
            {
                return;
            }

            savePending = false;
            try
            {
                writeStateLocked();
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Couldn't save playback state to {LastStatePath}", LastStatePath);
            }
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            stopped = true;
            saveTimer?.Dispose();
            saveTimer = null;
        }

        stoppingCts.Dispose();
    }

    private LastState? readSavedState()
    {
        if (!File.Exists(LastStatePath))
        {
            return null;
        }

        if (QuietHours.IsQuietTime(timeProvider))
        {
            // A restart overnight (e.g. a deploy) must not start music, and the
            // saved state would be stale by morning, so drop it.
            logger.LogInformation("Quiet hours; discarding {LastStatePath} instead of resuming playback", LastStatePath);
            tryDelete(LastStatePath);
            return null;
        }

        try
        {
            var state = JsonSerializer.Deserialize<LastState>(File.ReadAllText(LastStatePath));
            if (state is null)
            {
                logger.LogInformation("{LastStatePath} is empty; nothing to resume", LastStatePath);
            }

            return state;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Half-written by a power cut, or edited by hand. Never let it stop the app from starting.
            logger.LogWarning(ex, "Couldn't read {LastStatePath}; moving it to {CorruptPath} and starting without it", LastStatePath, CorruptStatePath);
            try
            {
                File.Move(LastStatePath, CorruptStatePath, overwrite: true);
            }
            catch (Exception moveEx) when (moveEx is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(moveEx, "Couldn't move {LastStatePath} aside; deleting it", LastStatePath);
                tryDelete(LastStatePath);
            }

            return null;
        }
    }

    private async Task restoreAsync(LastState saved, CancellationToken cancellationToken)
    {
        try
        {
            await library.WhenReady.WaitAsync(LibraryWaitLimit, timeProvider, cancellationToken);
            resume(saved);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Shutting down before the library finished loading: keep the saved state for the next start.
            return;
        }
        catch (TimeoutException)
        {
            logger.LogWarning("The music library took more than {Limit} to load; not resuming the saved playback", LibraryWaitLimit);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Couldn't resume the saved playback");
        }

        enableSaving();
    }

    private void resume(LastState saved)
    {
        if (player.StillPlaying)
        {
            logger.LogInformation("Something started playing while the library loaded; not resuming the saved state");
            return;
        }

        if (saved.StreamUrl is { } streamUrl)
        {
            logger.LogInformation("Resuming stream {StreamName}", saved.StreamName ?? streamUrl);
            player.PlayStream(streamUrl, saved.StreamName);
            return;
        }

        var byPath = new Dictionary<string, Song>(StringComparer.Ordinal);
        foreach (var song in library.Songs)
        {
            if (song.Path is { } path)
            {
                byPath.TryAdd(path, song);
            }
        }

        Song? resolve(Song? savedSong) => savedSong?.Path is { } path && byPath.TryGetValue(path, out var song) ? song : null;

        var queue = new List<Song>();
        var missing = 0;
        foreach (var savedSong in saved.Queue ?? [])
        {
            if (resolve(savedSong) is { } song)
            {
                queue.Add(song);
            }
            else
            {
                missing++;
            }
        }

        var current = resolve(saved.CurrentSong);
        if (current is null && saved.CurrentSong is not null)
        {
            missing++;
        }

        if (current is null && queue.Count > 0)
        {
            current = queue[0];
            queue.RemoveAt(0);
        }

        if (current is null)
        {
            logger.LogInformation("None of the saved songs are in the library any more; nothing to resume");
            return;
        }

        player.PlaySong(current);
        foreach (var song in queue)
        {
            player.EnqueueSong(song);
        }

        if (saved.PlayingPlaylistName is { } playlistName && saved.PlayingPlaylistSongs is { } playlistSongs)
        {
            playingPlaylist.Started(playlistName, playlistSongs);
        }

        logger.LogInformation("Resumed {SongPath} with {Queued} queued songs ({Missing} saved songs no longer in the library)",
            current.Path, queue.Count, missing);
    }

    private void enableSaving()
    {
        lock (gate)
        {
            saveEnabled = true;
        }

        // Whatever is playing now (the resumed songs, or something a user started) is the state to keep.
        scheduleSave();
    }

    private void onPlayerEvent(object? sender, string message) => scheduleSave();

    private void scheduleSave()
    {
        lock (gate)
        {
            // Changes that arrive while a save is pending are picked up by that save; a constant stream
            // of events (dragging the volume slider) can't postpone it.
            if (!saveEnabled || stopped || savePending)
            {
                return;
            }

            savePending = true;
            saveTimer ??= timeProvider.CreateTimer(_ => SaveNow(), state: null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            saveTimer.Change(SaveDelay, Timeout.InfiniteTimeSpan);
        }
    }

    // Callers hold gate.
    private void writeStateLocked()
    {
        var status = player.Status;
        if (!status.StillPlaying || status.CurrentSong is null)
        {
            if (File.Exists(LastStatePath))
            {
                // Don't leave behind a file as if we were playing.
                logger.LogDebug("Not playing anything; removing {LastStatePath}", LastStatePath);
                File.Delete(LastStatePath);
            }

            return;
        }

        var playlist = playingPlaylist.Current;
        var lastState = status.IsStream
            ? new LastState
            {
                StreamUrl = status.CurrentSong.Path,
                StreamName = status.StreamName,
            }
            : new LastState
            {
                CurrentSong = status.CurrentSong,
                Queue = player.SongQueue.ToList(),
                PlayingPlaylistName = playlist?.PlaylistName,
                PlayingPlaylistSongs = playlist?.SongPaths.ToList(),
            };

        AtomicFile.WriteAllText(LastStatePath, JsonSerializer.Serialize(lastState));
        logger.LogDebug("Saved playback state to {LastStatePath}", LastStatePath);
    }

    private void tryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Couldn't delete {Path}", path);
        }
    }

    public class LastState
    {
        public Song? CurrentSong { get; set; }
        public IEnumerable<Song>? Queue { get; set; }

        /// <summary>The playlist being played when the app stopped (see <see cref="PlayingPlaylistTracker"/>), if any.</summary>
        public string? PlayingPlaylistName { get; set; }

        public IReadOnlyList<string>? PlayingPlaylistSongs { get; set; }

        /// <summary>The radio stream that was playing, instead of a song and queue.</summary>
        public string? StreamUrl { get; set; }

        public string? StreamName { get; set; }
    }
}
