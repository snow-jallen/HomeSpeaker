using System.Diagnostics;
using System.Diagnostics.Metrics;
using HomeSpeaker.Server2.Data;
using HomeSpeaker.Server2.Telemetry;

namespace HomeSpeaker.Server2;

/// <summary>
/// The in-memory song catalog of the media folder.
/// <list type="bullet">
/// <item>Nothing is scanned in the constructor. <see cref="StartLoading"/> (called by <see cref="LifecycleEvents"/>
/// at startup) scans on a background thread, and reads before that finishes get an empty list; code that needs
/// the songs awaits <see cref="WhenReady"/>. A library nobody started loads on its first read instead.</item>
/// <item>Rescans are incremental: a file whose size and last-write time haven't changed keeps the song read
/// last time; only new or changed files have their tags read.</item>
/// <item>Song ids come from the file path (<see cref="SongIds"/>), so they survive rescans and restarts.</item>
/// <item>Only one thread rescans at a time; other readers get the previous list, which is swapped out whole.</item>
/// </list>
/// </summary>
public sealed class Mp3Library : IDisposable
{
    private const int SyncHistorySize = 20;
    private const string StartupReason = "startup";

    private static readonly TimeSpan debounceDelay = TimeSpan.FromSeconds(1);

    // A file written this recently may still be being copied (only its creation raised an event), so look again.
    private static readonly TimeSpan recentWriteWindow = TimeSpan.FromSeconds(10);

    private static readonly Counter<long> syncCounter = HomeSpeakerTelemetry.Meter.CreateCounter<long>(
        "homespeaker.library.syncs", description: "Rescans of the media folder, tagged by what asked for them");
    private static readonly Histogram<double> syncDuration = HomeSpeakerTelemetry.Meter.CreateHistogram<double>(
        "homespeaker.library.sync.duration", unit: "s", description: "How long a rescan took");
    private static readonly Counter<long> parseFailureCounter = HomeSpeakerTelemetry.Meter.CreateCounter<long>(
        "homespeaker.library.parse_failures", description: "Files whose tags could not be read during a rescan");
    private static readonly Counter<long> parsedFileCounter = HomeSpeakerTelemetry.Meter.CreateCounter<long>(
        "homespeaker.library.parsed_files", description: "Files whose tags were read (new or changed since the last rescan)");
    private static readonly Counter<long> staleReadCounter = HomeSpeakerTelemetry.Meter.CreateCounter<long>(
        "homespeaker.library.stale_reads", description: "Reads served the previous song list because a rescan was already running");
    private static readonly Counter<long> fileSystemEventCounter = HomeSpeakerTelemetry.Meter.CreateCounter<long>(
        "homespeaker.library.filesystem_events", description: "MP3 and folder create/delete/rename events from the watcher");

    private readonly IFileSource fileSource;
    private readonly ITagParser tagParser;
    private readonly IDataStore dataStore;
    private readonly ILogger<Mp3Library> logger;
    private readonly string rootFolder;
    private readonly object syncLock = new();
    private readonly object historyLock = new();
    private readonly Queue<LibrarySyncRecord> syncHistory = new();
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private FileSystemWatcher? watcher;
    private readonly Timer debounceTimer;
    private int dirty = 1;
    private string? dirtyReason = StartupReason;
    private string? lastFileSystemChange;
    private int loadStarted;
    private int backgroundRescanRunning;
    private volatile bool syncing;
    private bool disposed;
    private long generation;

    // Guarded by syncLock: what the last scan found per path, to skip unchanged files next time.
    private Dictionary<string, ScannedFile> scanned = new(StringComparer.Ordinal);

    public event EventHandler? LibraryChanged;

    public Mp3Library(IFileSource fileSource, ITagParser tagParser, IDataStore dataStore, ILogger<Mp3Library> logger)
    {
        this.fileSource = fileSource ?? throw new ArgumentNullException(nameof(fileSource));
        this.tagParser = tagParser ?? throw new ArgumentNullException(nameof(tagParser));
        this.dataStore = dataStore ?? throw new ArgumentNullException(nameof(dataStore));
        this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
        rootFolder = fileSource.RootFolder.Replace("~", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), StringComparison.Ordinal);
        this.logger.LogInformation("Initialized with fileSource {RootFolder}", fileSource.RootFolder);

        debounceTimer = new Timer(onDebounceElapsed, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        startFileSystemWatcher();
    }

    public string RootFolder => fileSource.RootFolder;

    /// <summary>Completes when the first scan has finished (successfully or not).</summary>
    public Task WhenReady => ready.Task;

    /// <summary>True once the first scan has finished; before that <see cref="Songs"/> may be empty.</summary>
    public bool IsLoaded => ready.Task.IsCompleted;

    /// <summary>True when the files changed since the last rescan; the next read of <see cref="Songs"/> rescans.</summary>
    public bool IsDirty => Volatile.Read(ref dirty) == 1;

    /// <summary>Songs in the current list, without triggering a rescan when dirty.</summary>
    public int SongCount => dataStore.GetSongs().Count();

    /// <summary>Goes up by one each time a rescan swaps in a new song list, so caches built from <see cref="Songs"/> know when to rebuild.</summary>
    public long Generation => Interlocked.Read(ref generation);

    /// <summary>True while a rescan is running.</summary>
    public bool IsSyncing => syncing;

    /// <summary>The most recent rescans, oldest first.</summary>
    public IReadOnlyList<LibrarySyncRecord> SyncHistory
    {
        get
        {
            lock (historyLock)
            {
                return syncHistory.ToList();
            }
        }
    }

    public IEnumerable<Shared.Song> Songs
    {
        get
        {
            if (IsDirty)
            {
                if (Volatile.Read(ref loadStarted) == 1 && !IsLoaded)
                {
                    // The first scan is running in the background; don't make this reader wait ~20 s for it.
                    staleReadCounter.Add(1);
                }
                else
                {
                    Volatile.Write(ref loadStarted, 1);
                    refreshIfDirty();
                }
            }

            return dataStore.GetSongs();
        }
    }

    /// <summary>Starts the first scan on a background thread (once); returns <see cref="WhenReady"/>.</summary>
    public Task StartLoading()
    {
        if (Interlocked.Exchange(ref loadStarted, 1) == 0)
        {
            rescanInBackground();
        }

        return WhenReady;
    }

    /// <summary>Flags the library for a rescan on the next read. <paramref name="reason"/> shows up in telemetry.</summary>
    public void MarkDirty(string reason)
    {
        Volatile.Write(ref dirtyReason, reason);
        Volatile.Write(ref dirty, 1);
    }

    /// <summary>
    /// Whether a watcher event at <paramref name="fullPath"/> can change the library: an .mp3 file or a folder
    /// (a moved-in album raises only a folder event), and nothing under a dot-folder such as <c>.photo-cache</c>.
    /// </summary>
    public static bool IsRelevantChange(string rootFolder, string fullPath, bool isDirectory)
    {
        ArgumentNullException.ThrowIfNull(rootFolder);
        ArgumentNullException.ThrowIfNull(fullPath);

        var relative = Path.GetRelativePath(rootFolder, fullPath);
        if (relative == "." || relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
        {
            return false;
        }

        foreach (var segment in relative.Split('/', '\\'))
        {
            if (segment.StartsWith('.'))
            {
                return false;
            }
        }

        return isDirectory || fullPath.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        if (!disposed)
        {
            debounceTimer.Dispose();
            watcher?.Dispose();
            disposed = true;
        }
    }

    internal void DeleteSong(int songId)
    {
        var song = Songs.Where(s => s.SongId == songId).FirstOrDefault();
        if (song?.Path == null)
        {
            return;
        }

        logger.LogWarning("Deleting song# {SongId} at {Path}", songId, song.Path);
        fileSource.SoftDelete(song.Path);
        MarkDirty("song-deleted");
    }

    internal void UpdateSong(int songId, string name, string artist, string album)
    {
        logger.LogInformation("Updating song# {SongId} with name: {Name}, artist: {Artist}, album: {Album}", songId, name, artist, album);

        // Find the song to get its file path
        var song = Songs.Where(s => s.SongId == songId).FirstOrDefault();
        if (song?.Path == null)
        {
            logger.LogWarning("Song with ID {SongId} not found", songId);
            return;
        }

        // Update the MP3 file tags
        tagParser.UpdateSongTags(song.Path, name, artist, album);

        // Update the in-memory data store
        dataStore.UpdateSong(songId, name, artist, album);

        logger.LogInformation("Successfully updated song# {SongId} both in file and in memory", songId);
    }

    private static string reasonCategory(string reason)
    {
        // Metric tags need a small fixed set of values; the full reason (with file names) goes to the trace and history.
        var separator = reason.IndexOfAny([':', ' ']);
        return separator > 0 ? reason[..separator] : reason;
    }

    private void startFileSystemWatcher()
    {
        if (!Directory.Exists(rootFolder))
        {
            logger.LogWarning("Media folder {RootFolder} does not exist; filesystem watcher not started.", rootFolder);
            return;
        }

        try
        {
            // No filter and no LastWrite: names only, so SQLite WAL writes and the photo cache's churn don't wake
            // us, while folder events (an album moved in with mv) do. Events are filtered in IsRelevantChange.
            watcher = new FileSystemWatcher(rootFolder)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
            };

            watcher.Created += onFileSystemChanged;
            watcher.Deleted += onFileSystemChanged;
            watcher.Renamed += onFileSystemRenamed;
            watcher.Error += onWatcherError;
            watcher.EnableRaisingEvents = true;

            logger.LogInformation("Filesystem watcher started for {RootFolder}", rootFolder);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or PlatformNotSupportedException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Couldn't start the filesystem watcher for {RootFolder}; new files show up on the next rescan", rootFolder);
        }
    }

    private void onFileSystemChanged(object sender, FileSystemEventArgs e)
    {
        var isDirectory = e.ChangeType == WatcherChangeTypes.Deleted ? wasKnownFolder(e.FullPath) : Directory.Exists(e.FullPath);
        if (!IsRelevantChange(rootFolder, e.FullPath, isDirectory))
        {
            return;
        }

        noteChange(e.ChangeType, e.FullPath);
    }

    private void onFileSystemRenamed(object sender, RenamedEventArgs e)
    {
        var newIsDirectory = Directory.Exists(e.FullPath);
        var relevant = IsRelevantChange(rootFolder, e.FullPath, newIsDirectory)
            || IsRelevantChange(rootFolder, e.OldFullPath, newIsDirectory || wasKnownFolder(e.OldFullPath));
        if (relevant)
        {
            noteChange(e.ChangeType, e.FullPath);
        }
    }

    private void onWatcherError(object sender, ErrorEventArgs e)
    {
        // Usually an inotify queue overflow: events were lost, so rescan everything.
        logger.LogWarning(e.GetException(), "Filesystem watcher error; rescanning the library");
        lastFileSystemChange = "filesystem overflow";
        debounceTimer.Change(debounceDelay, Timeout.InfiniteTimeSpan);

        if (e.GetException() is not InternalBufferOverflowException && watcher is { } w)
        {
            try
            {
                w.EnableRaisingEvents = false;
                w.EnableRaisingEvents = true;
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                logger.LogWarning(ex, "Couldn't restart the filesystem watcher");
            }
        }
    }

    private void noteChange(WatcherChangeTypes changeType, string fullPath)
    {
        logger.LogDebug("Detected filesystem change ({ChangeType}): {Path}", changeType, fullPath);
        fileSystemEventCounter.Add(1, new KeyValuePair<string, object?>("change_type", changeType.ToString()));
        lastFileSystemChange = $"filesystem {changeType}: {Path.GetFileName(fullPath)}";

        // Debounce: reset the timer so rapid successive changes result in a single rescan.
        debounceTimer.Change(debounceDelay, Timeout.InfiniteTimeSpan);
    }

    // A deleted path no longer exists, so ask the library whether songs lived under it.
    private bool wasKnownFolder(string fullPath)
    {
        var prefix = fullPath.TrimEnd('/', '\\') + Path.DirectorySeparatorChar;
        return dataStore.GetSongs().Any(s => s.Path is { } path && path.StartsWith(prefix, StringComparison.Ordinal));
    }

    private void onDebounceElapsed(object? state)
    {
        MarkDirty(lastFileSystemChange ?? "filesystem");
        rescanInBackground();
    }

    // Rescans on a pool thread, repeating while changes keep arriving, then tells listeners.
    // (The Music page also refreshes this way when the first scan finishes.)
    private void rescanInBackground()
    {
        if (Interlocked.Exchange(ref backgroundRescanRunning, 1) == 1)
        {
            // The running one loops while dirty, so it will pick this change up.
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                var before = Generation;
                while (IsDirty && !disposed)
                {
                    // Off the request path, so waiting for a reader's rescan to finish is fine.
                    refresh(wait: true);
                }

                if (Generation != before)
                {
                    LibraryChanged?.Invoke(this, EventArgs.Empty);
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Background library rescan failed");
            }
            finally
            {
                Volatile.Write(ref backgroundRescanRunning, 0);
            }
        });
    }

    private void refreshIfDirty() => refresh(wait: false);

    private void refresh(bool wait)
    {
        // Only one thread rescans; readers get the current list rather than queueing up behind the lock and
        // each running another rescan (which kept the SD card busy indefinitely).
        if (wait)
        {
            Monitor.Enter(syncLock);
        }
        else if (!Monitor.TryEnter(syncLock))
        {
            staleReadCounter.Add(1);
            return;
        }

        try
        {
            // Clear the flag before scanning so a change that lands mid-rescan triggers exactly one more.
            if (Interlocked.Exchange(ref dirty, 0) == 1)
            {
                syncLibrary(Interlocked.Exchange(ref dirtyReason, null) ?? "unknown");
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Library rescan failed; will retry on the next read");
            if (!wait)
            {
                // Not from the background loop, which would spin on a folder that can't be read.
                MarkDirty("retry after failure");
            }
        }
        finally
        {
            Monitor.Exit(syncLock);

            // Even a failed first scan counts as "ready", so nobody waits forever on an unreadable folder.
            ready.TrySetResult();
        }
    }

    // Callers hold syncLock.
    private void syncLibrary(string reason)
    {
        using var activity = HomeSpeakerTelemetry.ActivitySource.StartActivity("library.sync");
        activity?.SetTag("homespeaker.library.sync.reason", reason);
        logger.LogInformation("Synchronizing MP3 library ({Reason}).", reason);

        syncing = true;
        var startedUtc = DateTimeOffset.UtcNow;
        var readBefore = LinuxProcStats.DiskReadBytes();
        var stopwatch = Stopwatch.StartNew();
        var songs = new List<Shared.Song>();
        var next = new Dictionary<string, ScannedFile>(StringComparer.Ordinal);
        var files = 0;
        var failures = 0;
        var parsed = 0;
        var stillBeingWritten = false;
        var recentCutoff = DateTime.UtcNow - recentWriteWindow;
        try
        {
            foreach (var file in fileSource.GetAllMp3s())
            {
                files++;
                var stamp = fileSource.GetStamp(file);
                if (stamp is { } s && s.LastWriteUtc > recentCutoff)
                {
                    stillBeingWritten = true;
                }

                if (stamp is not null && scanned.TryGetValue(file, out var known) && known.Stamp == stamp)
                {
                    next[file] = known;
                    if (known.Song is null)
                    {
                        failures++;
                    }
                    else
                    {
                        songs.Add(known.Song);
                    }

                    continue;
                }

                parsed++;
                try
                {
                    var song = tagParser.CreateSong(file);
                    next[file] = new ScannedFile(stamp, song);
                    songs.Add(song);
                }
                catch (Exception ex)
                {
                    failures++;

                    // Remembered with its stamp, so an unreadable file isn't retried (or logged) until it changes.
                    next[file] = new ScannedFile(stamp, null);
                    logger.LogWarning("Couldn't read the tags of {Path}: {Error}", file, ex.Message);
                }
            }

            SongIds.Assign(songs, rootFolder);
            dataStore.ReplaceAll(songs);
            scanned = next;
            Interlocked.Increment(ref generation);
        }
        finally
        {
            syncing = false;
        }

        if (stillBeingWritten)
        {
            // A file is probably still being copied (its creation was the only event); look again once it settles.
            lastFileSystemChange = "filesystem settle";
            debounceTimer.Change(recentWriteWindow, Timeout.InfiniteTimeSpan);
        }

        stopwatch.Stop();
        var readBytes = LinuxProcStats.DiskReadBytes() - readBefore;
        var record = new LibrarySyncRecord(startedUtc, stopwatch.Elapsed, reason, files, failures, readBytes);
        lock (historyLock)
        {
            syncHistory.Enqueue(record);
            while (syncHistory.Count > SyncHistorySize)
            {
                syncHistory.Dequeue();
            }
        }

        var reasonTag = new KeyValuePair<string, object?>("reason", reasonCategory(reason));
        syncCounter.Add(1, reasonTag);
        syncDuration.Record(stopwatch.Elapsed.TotalSeconds, reasonTag);
        parsedFileCounter.Add(parsed);
        if (failures > 0)
        {
            parseFailureCounter.Add(failures);
        }

        activity?.SetTag("homespeaker.library.files", files);
        activity?.SetTag("homespeaker.library.parsed_files", parsed);
        activity?.SetTag("homespeaker.library.parse_failures", failures);
        activity?.SetTag("homespeaker.library.disk_read_bytes", readBytes);
        logger.LogInformation(
            "Sync Completed! {Count} songs in database. {Files} files, {Parsed} read, {Failures} unreadable, {Seconds:F1}s, {ReadMB:F1} MB read from disk.",
            songs.Count, files, parsed, failures, stopwatch.Elapsed.TotalSeconds, readBytes / 1048576.0);
    }

    private sealed record ScannedFile(FileStamp? Stamp, Shared.Song? Song);
}
