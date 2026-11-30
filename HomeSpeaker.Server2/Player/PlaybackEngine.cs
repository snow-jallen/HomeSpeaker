using HomeSpeaker.Server2.Services;
using HomeSpeaker.Shared;

namespace HomeSpeaker.Server2.Player;

/// <summary>
/// The playback logic both OS players share: the queue, repeat, the sleep timer, what happens when a
/// player process ends, retrying when the audio device is gone and reconnecting dropped radio streams.
/// The OS-specific part (which process to start) is an <see cref="IPlaybackLauncher"/>.
/// </summary>
/// <remarks>
/// Every transport operation and every process exit runs under one lock, and each started process gets a
/// run id, so an exit from a process that is no longer current (it was skipped, stopped or replaced) is
/// ignored instead of advancing the queue a second time. <see cref="PlayerEvent"/> is raised after the lock
/// is released.
/// </remarks>
public sealed class PlaybackEngine : IDisposable
{
    /// <summary>A song process that fails within this long of starting counts as a fast failure.</summary>
    public static readonly TimeSpan FastFailWindow = TimeSpan.FromSeconds(2);

    /// <summary>A stream that has played this long counts as connected again, resetting the reconnect backoff.</summary>
    public static readonly TimeSpan StreamStableAfter = TimeSpan.FromSeconds(30);

    /// <summary>How long a dropped stream is retried before giving up.</summary>
    public static readonly TimeSpan StreamGiveUpAfter = TimeSpan.FromMinutes(30);

    /// <summary>After this many fast failures in a row the queue stops advancing and the song is retried with backoff.</summary>
    public const int FastFailuresBeforeBackoff = 3;

    public const string ProblemPrefix = "Playback problem: ";

    private readonly IPlaybackLauncher launcher;
    private readonly TimeProvider timeProvider;
    private readonly ILogger logger;
    private readonly IcyMetadataReader? icyReader;
    private readonly PlaybackQueue queue = new();
    private readonly SleepTimer sleepTimer;
    private readonly Lock gate = new();

    // Written under gate; read without it by the status getters.
    private volatile IPlaybackProcess? process;
    private volatile Song? currentSong;
    private volatile string? streamUrl;
    private volatile string? streamName;
    private volatile PlayerStatus progress = new();
    private volatile string? problem;
    private volatile bool retryPending;
    private volatile bool repeatMode;
    private int runId;

    // Only touched under gate.
    private DateTimeOffset runStartedAt;
    private ITimer? healthTimer;
    private ITimer? retryTimer;
    private int retryId;
    private Song? stoppedSong;
    private string? stoppedStreamUrl;
    private string? stoppedStreamName;
    private int consecutiveFastFailures;
    private int streamReconnectAttempt;
    private DateTimeOffset? streamDroppedAt;
    private bool disposed;

    public PlaybackEngine(IPlaybackLauncher launcher, TimeProvider timeProvider, ILogger logger, IcyMetadataReader? icyReader = null)
    {
        this.launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
        this.timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
        this.icyReader = icyReader;
        sleepTimer = new SleepTimer(timeProvider, onSleepTimerExpired);
        if (icyReader is not null)
        {
            icyReader.TitleChanged += onStreamTitle;
        }
    }

    public event EventHandler<string>? PlayerEvent;

    /// <summary>True while a process is running (or about to be retried), until its exit has been handled.</summary>
    public bool StillPlaying => process is not null || retryPending;

    public PlayerStatus Status => progress with
    {
        CurrentSong = currentSong,
        IsStream = streamUrl is not null,
        StreamName = streamName,
        StillPlaying = StillPlaying,
    };

    /// <summary>Why playback isn't working right now (device failing, stream reconnecting), or null.</summary>
    public string? Problem => problem;

    public IEnumerable<Song> SongQueue => queue.Snapshot();

    public bool SleepTimerActive => sleepTimer.IsActive;

    public TimeSpan? SleepTimerRemaining => sleepTimer.Remaining;

    public bool RepeatMode
    {
        get => repeatMode;
        set
        {
            repeatMode = value;
            logger.LogInformation("Repeat mode set to {RepeatMode}", value);
            raise(value ? "Repeat mode: ON" : "Repeat mode: OFF");
        }
    }

    public void PlaySong(Song song)
    {
        ArgumentNullException.ThrowIfNull(song);
        var events = new List<string>();
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            cancelRetryLocked();
            clearStreamLocked();
            startSongLocked(song, events);
        }

        raise(events);
    }

    public void PlayStream(string streamUrl, string? name = null)
    {
        // Only http/https, and the escaped form, so the URL can't smuggle extra VLC options.
        var url = StreamUrl.Normalize(streamUrl)
            ?? throw new ArgumentException("Stream URL must be an absolute http or https URL.", nameof(streamUrl));

        var events = new List<string>();
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            cancelRetryLocked();
            stopProcessLocked();
            clearStreamLocked();
            problem = null;
            currentSong = new Song { Name = name ?? url, Path = url };
            this.streamUrl = url;
            streamName = name ?? url;
            progress = new PlayerStatus();
            stoppedSong = null;
            stoppedStreamUrl = null;
            stoppedStreamName = null;
            startStreamLocked(url, events);
        }

        raise(events);
    }

    public void EnqueueSong(Song song)
    {
        ArgumentNullException.ThrowIfNull(song);
        var events = new List<string>();
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            if (StillPlaying)
            {
                queue.Enqueue(song);
                logger.LogDebug("Queued {SongPath}; {Count} songs waiting", song.Path, queue.Count);
            }
            else
            {
                cancelRetryLocked();
                clearStreamLocked();
                startSongLocked(song, events);
            }
        }

        raise(events);
    }

    public void ClearQueue() => queue.Clear();

    public void ShuffleQueue() => queue.Shuffle();

    /// <summary>Replaces the queue with the songs at <paramref name="paths"/>; paths no longer in <paramref name="library"/> are skipped.</summary>
    public void UpdateQueue(IEnumerable<string> paths, IEnumerable<Song> library)
    {
        var missing = queue.ReplaceWithPaths(paths, library);
        if (missing > 0)
        {
            logger.LogWarning("Updated the queue without {Missing} songs that are no longer in the library", missing);
        }
    }

    public void ResumePlay()
    {
        var events = new List<string>();
        lock (gate)
        {
            if (disposed || StillPlaying)
            {
                return;
            }

            if (stoppedStreamUrl is { } url)
            {
                var name = stoppedStreamName;
                problem = null;
                currentSong = new Song { Name = name ?? url, Path = url };
                streamUrl = url;
                streamName = name ?? url;
                progress = new PlayerStatus();
                stoppedStreamUrl = null;
                stoppedStreamName = null;
                startStreamLocked(url, events);
            }
            else if (stoppedSong is { } song)
            {
                startSongLocked(song, events);
            }
            else if (queue.TryDequeue(out var next))
            {
                startSongLocked(next, events);
            }
        }

        raise(events);
    }

    public void SkipToNext()
    {
        var events = new List<string>();
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            cancelRetryLocked();
            rememberStoppedLocked();
            stopProcessLocked();
            clearStreamLocked();
            currentSong = null;
            progress = new PlayerStatus();
            if (queue.TryDequeue(out var next))
            {
                startSongLocked(next, events);
            }
        }

        raise(events);
    }

    public void Stop()
    {
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            cancelRetryLocked();
            rememberStoppedLocked();
            stopProcessLocked();
            clearStreamLocked();
            currentSong = null;
            progress = new PlayerStatus();
            problem = null;
            consecutiveFastFailures = 0;

            // Inside the lock: done after a new song started, this would kill that song.
            killStraysLocked();
        }
    }

    /// <exception cref="ArgumentOutOfRangeException">Unless <paramref name="minutes"/> is 1-720.</exception>
    public void SetSleepTimer(int minutes)
    {
        sleepTimer.Start(minutes);
        logger.LogInformation("Sleep timer set for {Minutes} minutes", minutes);
        raise($"Sleep timer: {minutes} min");
    }

    public void CancelSleepTimer()
    {
        if (sleepTimer.Cancel())
        {
            logger.LogInformation("Sleep timer cancelled");
            raise("Sleep timer: cancelled");
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            cancelRetryLocked();
            stopProcessLocked();
            clearStreamLocked();
            killStraysLocked();
        }

        sleepTimer.Dispose();
        if (icyReader is not null)
        {
            icyReader.TitleChanged -= onStreamTitle;
            icyReader.Dispose();
        }
    }

    private void onSleepTimerExpired()
    {
        logger.LogInformation("Sleep timer expired, stopping playback");
        Stop();
        queue.Clear();
        raise("Sleep timer: stopped");
    }

    private void onStreamTitle(string title)
    {
        lock (gate)
        {
            if (streamUrl is not null && currentSong is { } song)
            {
                currentSong = song with { Name = title };
            }
        }
    }

    private void onProgress(int id, PlayerStatus status)
    {
        if (Volatile.Read(ref runId) == id)
        {
            progress = status;
        }
    }

    private void onExited(int id, int exitCode)
    {
        var events = new List<string>();
        lock (gate)
        {
            // Exits of processes we killed or replaced: the transport operation that did it already moved on.
            if (disposed || id != runId || process is null)
            {
                return;
            }

            var ranFor = timeProvider.GetUtcNow() - runStartedAt;
            releaseProcessLocked();
            if (streamUrl is { } url)
            {
                streamEndedLocked(url, exitCode, events);
            }
            else
            {
                songEndedLocked(exitCode, ranFor, events);
            }
        }

        raise(events);
    }

    private void onHealthy(int id)
    {
        var events = new List<string>();
        lock (gate)
        {
            if (disposed || id != runId || process is null)
            {
                return;
            }

            healthTimer?.Dispose();
            healthTimer = null;
            if (streamUrl is not null)
            {
                streamReconnectAttempt = 0;
                streamDroppedAt = null;
            }

            markHealthyLocked(events);
        }

        raise(events);
    }

    private void onRetryDue(int id, Action<List<string>> retryLocked)
    {
        var events = new List<string>();
        lock (gate)
        {
            if (disposed || id != retryId)
            {
                return;
            }

            retryTimer?.Dispose();
            retryTimer = null;
            retryPending = false;
            retryLocked(events);
        }

        raise(events);
    }

    private void startSongLocked(Song song, List<string> events)
    {
        stopProcessLocked();
        currentSong = song;
        stoppedSong = null;
        stoppedStreamUrl = null;
        stoppedStreamName = null;
        progress = new PlayerStatus();
        var id = ++runId;
        runStartedAt = timeProvider.GetUtcNow();
        logger.LogInformation("Starting to play {SongPath}", song.Path);
        try
        {
            process = launcher.StartSong(song, status => onProgress(id, status), code => onExited(id, code));
        }
        catch (Exception ex)
        {
            // E.g. the player binary is missing. Treat it like a process that died at once.
            logger.LogWarning(ex, "Couldn't start the player for {SongPath}", song.Path);
            process = null;
            songEndedLocked(-1, TimeSpan.Zero, events);
            return;
        }

        startHealthTimerLocked(id, FastFailWindow);
        events.Add("Playing " + song.Name);
    }

    private void startStreamLocked(string url, List<string> events)
    {
        stopProcessLocked();
        var id = ++runId;
        runStartedAt = timeProvider.GetUtcNow();
        logger.LogInformation("Starting vlc {StreamUrl}", url);
        try
        {
            process = launcher.StartStream(url, code => onExited(id, code));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Couldn't start the stream player for {StreamUrl}", url);
            process = null;
            streamEndedLocked(url, -1, events);
            return;
        }

        icyReader?.Start(url);
        startHealthTimerLocked(id, StreamStableAfter);
    }

    private void songEndedLocked(int exitCode, TimeSpan ranFor, List<string> events)
    {
        var song = currentSong;
        if (exitCode != 0 && ranFor < FastFailWindow)
        {
            consecutiveFastFailures++;
            if (consecutiveFastFailures == 1)
            {
                logger.LogWarning("{SongPath} stopped after {Milliseconds:F0} ms with exit code {ExitCode}; the audio device or the file may be missing",
                    song?.Path, ranFor.TotalMilliseconds, exitCode);
            }
            else
            {
                logger.LogDebug("{SongPath} failed again (exit code {ExitCode}, {Failures} in a row)", song?.Path, exitCode, consecutiveFastFailures);
            }

            if (consecutiveFastFailures >= FastFailuresBeforeBackoff && song is not null)
            {
                // Stop consuming the queue: retry this song until the device comes back.
                var delay = PlaybackBackoff.DeviceRetryDelay(consecutiveFastFailures - FastFailuresBeforeBackoff);
                var message = $"Playback keeps failing (exit code {exitCode}); retrying in {delay.TotalSeconds:0} s";
                if (problem is null)
                {
                    logger.LogWarning("Playback failed {Failures} times in a row; holding the queue and retrying {SongPath} with backoff",
                        consecutiveFastFailures, song.Path);
                }
                else
                {
                    logger.LogDebug("Retrying {SongPath} in {Delay}", song.Path, delay);
                }

                problem = message;
                events.Add(ProblemPrefix + message);
                progress = new PlayerStatus();
                scheduleRetryLocked(delay, evts => startSongLocked(song, evts));
                return;
            }
        }
        else
        {
            markHealthyLocked(events);
        }

        advanceLocked(events);
    }

    private void streamEndedLocked(string url, int exitCode, List<string> events)
    {
        icyReader?.Stop();
        if (queue.Count > 0)
        {
            // Songs were queued behind the stream; play them rather than reconnecting.
            clearStreamLocked();
            advanceLocked(events);
            return;
        }

        var now = timeProvider.GetUtcNow();
        streamDroppedAt ??= now;
        if (now - streamDroppedAt.Value >= StreamGiveUpAfter)
        {
            logger.LogWarning("Stream {StreamUrl} has been down since {Since}; giving up", url, streamDroppedAt);
            var name = streamName;
            clearStreamLocked();
            currentSong = null;
            progress = new PlayerStatus();
            problem = null;
            events.Add("Stream lost: " + (name ?? url));
            return;
        }

        var delay = PlaybackBackoff.StreamReconnectDelay(streamReconnectAttempt++);
        if (streamReconnectAttempt == 1)
        {
            logger.LogWarning("Stream {StreamUrl} ended unexpectedly (exit code {ExitCode}); reconnecting in {Delay}", url, exitCode, delay);
        }
        else
        {
            logger.LogInformation("Stream {StreamUrl} still down (attempt {Attempt}); reconnecting in {Delay}", url, streamReconnectAttempt, delay);
        }

        problem = $"Stream dropped; reconnecting in {delay.TotalSeconds:0} s";
        events.Add(ProblemPrefix + problem);
        scheduleRetryLocked(delay, evts =>
        {
            if (streamUrl == url)
            {
                startStreamLocked(url, evts);
            }
        });
    }

    private void advanceLocked(List<string> events)
    {
        var finished = currentSong;
        currentSong = null;
        progress = new PlayerStatus();
        if (queue.TryDequeue(out var next))
        {
            startSongLocked(next, events);
        }
        else if (repeatMode && finished is not null)
        {
            logger.LogInformation("Repeat mode on, replaying {SongName}", finished.Name);
            startSongLocked(finished, events);
        }
        else
        {
            logger.LogInformation("Nothing left in the queue; playback finished.");
            events.Add("Queue finished");
        }
    }

    private void markHealthyLocked(List<string> events)
    {
        consecutiveFastFailures = 0;
        if (problem is not null)
        {
            problem = null;
            logger.LogInformation("Playback recovered");
            events.Add("Playback recovered");
        }
    }

    private void rememberStoppedLocked()
    {
        if (streamUrl is { } url)
        {
            stoppedStreamUrl = url;
            stoppedStreamName = streamName;
            stoppedSong = null;
        }
        else if (currentSong is { } song)
        {
            stoppedSong = song;
            stoppedStreamUrl = null;
            stoppedStreamName = null;
        }
    }

    private void clearStreamLocked()
    {
        if (streamUrl is not null)
        {
            icyReader?.Stop();

            // A "reconnecting" problem belongs to the stream that is going away.
            problem = null;
        }

        streamUrl = null;
        streamName = null;
        streamReconnectAttempt = 0;
        streamDroppedAt = null;
    }

    private void startHealthTimerLocked(int id, TimeSpan after)
    {
        healthTimer?.Dispose();
        healthTimer = timeProvider.CreateTimer(_ => onHealthy(id), state: null, after, Timeout.InfiniteTimeSpan);
    }

    private void scheduleRetryLocked(TimeSpan delay, Action<List<string>> retryLocked)
    {
        cancelRetryLocked();
        var id = retryId;
        retryPending = true;
        retryTimer = timeProvider.CreateTimer(_ => onRetryDue(id, retryLocked), state: null, delay, Timeout.InfiniteTimeSpan);
    }

    private void cancelRetryLocked()
    {
        retryId++;
        retryTimer?.Dispose();
        retryTimer = null;
        retryPending = false;
    }

    // Stops the current process; its exit (if it still arrives) is ignored because the run id moves on.
    private void stopProcessLocked()
    {
        healthTimer?.Dispose();
        healthTimer = null;
        var running = process;
        if (running is null)
        {
            return;
        }

        process = null;
        runId++;
        try
        {
            running.Kill();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Error stopping player process");
        }
        finally
        {
            running.Dispose();
        }
    }

    private void releaseProcessLocked()
    {
        healthTimer?.Dispose();
        healthTimer = null;
        var exited = process;
        process = null;
        exited?.Dispose();
    }

    private void killStraysLocked()
    {
        try
        {
            launcher.KillStrays();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Error cleaning up audio processes");
        }
    }

    private void raise(string message)
    {
        try
        {
            PlayerEvent?.Invoke(this, message);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "A PlayerEvent handler failed for {Message}", message);
        }
    }

    private void raise(List<string> events)
    {
        foreach (var message in events)
        {
            raise(message);
        }
    }
}
