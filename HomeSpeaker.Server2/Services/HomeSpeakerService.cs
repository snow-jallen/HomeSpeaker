using HomeSpeaker.Server2.Data;
using HomeSpeaker.Server2.Models;
using HomeSpeaker.Server2.Services.YouTube;
using Microsoft.EntityFrameworkCore;
using SharedPlayerStatus = HomeSpeaker.Shared.PlayerStatus;

namespace HomeSpeaker.Server2.Services;

/// <summary>
/// Server-side service for Blazor components. Provides direct access to backend music player functionality.
/// Scoped (one per circuit or request) but listens to singletons, so it unsubscribes on dispose; otherwise every
/// prerender and circuit would stay reachable from the player and leak its whole scope.
/// </summary>
public sealed class HomeSpeakerService : IDisposable
{
    private readonly ILogger<HomeSpeakerService> logger;
    private readonly Mp3Library library;
    private readonly IMusicPlayer musicPlayer;
    private readonly YoutubeService youtubeService;
    private readonly PlaylistService playlistService;
    private readonly RadioStreamService radioStreamService;
    private readonly IServiceProvider serviceProvider;
    private readonly PlayerStateService playerStateService;

    private bool disposed;

    /// <summary>The speaker's queue changed: from this circuit's own calls, or (via <see cref="PlayerStateService"/>)
    /// from any other device, the watch, Siri or Autoplay.</summary>
    public event EventHandler? QueueChanged;

    /// <summary>A player event (its message), from any source.</summary>
    public event Action<string>? StatusChanged;

    public event EventHandler? LibraryChanged;

    public HomeSpeakerService(
        ILogger<HomeSpeakerService> logger,
        Mp3Library library,
        IMusicPlayer musicPlayer,
        YoutubeService youtubeService,
        PlaylistService playlistService,
        RadioStreamService radioStreamService,
        IServiceProvider serviceProvider,
        PlayerStateService playerStateService)
    {
        this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
        this.library = library ?? throw new ArgumentNullException(nameof(library));
        this.musicPlayer = musicPlayer ?? throw new ArgumentNullException(nameof(musicPlayer));
        this.youtubeService = youtubeService;
        this.playlistService = playlistService;
        this.radioStreamService = radioStreamService;
        this.serviceProvider = serviceProvider;
        this.playerStateService = playerStateService;

        this.musicPlayer.PlayerEvent += onPlayerEvent;
        this.library.LibraryChanged += onLibraryChanged;
        this.playerStateService.QueueChanged += onSharedQueueChanged;
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        musicPlayer.PlayerEvent -= onPlayerEvent;
        library.LibraryChanged -= onLibraryChanged;
        playerStateService.QueueChanged -= onSharedQueueChanged;
        QueueChanged = null;
        StatusChanged = null;
        LibraryChanged = null;
    }

    private void onPlayerEvent(object? sender, string message) => StatusChanged?.Invoke(message);

    private void onLibraryChanged(object? sender, EventArgs e) => LibraryChanged?.Invoke(this, e);

    private void onSharedQueueChanged() => QueueChanged?.Invoke(this, EventArgs.Empty);

    // Volume
    public async Task SetVolumeAsync(int volume0to100)
    {
        await Task.Run(() => musicPlayer.SetVolume(volume0to100));
        playerStateService.UpdateVolume(volume0to100);
    }

    public async Task<int> GetVolumeAsync()
    {
        return await musicPlayer.GetVolume();
    }

    // Player status - returns clean domain model
    public Task<SharedPlayerStatus> GetStatusAsync() => PlayerStatusReader.ReadAsync(musicPlayer);

    // Queue management
    public async Task UpdateQueueAsync(List<SongViewModel> songs)
    {
        await Task.Run(() =>
        {
            musicPlayer.ClearQueue();
            foreach (var song in songs)
            {
                if (string.IsNullOrWhiteSpace(song.Path))
                {
                    continue;
                }

                var fullSong = library.Songs.FirstOrDefault(s => s.Path == song.Path);
                if (fullSong != null)
                {
                    musicPlayer.EnqueueSong(fullSong);
                }
            }
        });
        QueueChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<IEnumerable<SongViewModel>> GetPlayQueueAsync()
    {
        return await Task.FromResult(musicPlayer.SongQueue.Select(s => s.ToSongViewModel()));
    }

    public async Task ClearQueueAsync()
    {
        await Task.Run(() => musicPlayer.ClearQueue());
        QueueChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task ShuffleQueueAsync()
    {
        await Task.Run(() => musicPlayer.ShuffleQueue());
        QueueChanged?.Invoke(this, EventArgs.Empty);
    }

    // Playback control
    public async Task PlaySongAsync(int songId)
    {
        await Task.Run(() =>
        {
            var song = library.Songs.FirstOrDefault(s => s.SongId == songId);
            if (song != null)
            {
                replaceQueueAndStartPlayback([song]);
            }
        });
    }

    public async Task PlaySongsAsync(IEnumerable<SongViewModel> songs)
    {
        ArgumentNullException.ThrowIfNull(songs);

        await Task.Run(() =>
        {
            // Prefer the path: it identifies the file, while an id from an older page could match a different song.
            var allSongs = library.Songs;
            var songsToPlay = songs
                .Select(songViewModel =>
                    (!string.IsNullOrWhiteSpace(songViewModel.Path) ? allSongs.FirstOrDefault(song => song.Path == songViewModel.Path) : null)
                    ?? allSongs.FirstOrDefault(song => song.SongId == songViewModel.SongId))
                .Where(song => song != null)
                .Cast<HomeSpeaker.Shared.Song>()
                .ToList();

            if (songsToPlay.Count > 0)
            {
                replaceQueueAndStartPlayback(songsToPlay);
            }
        });
    }

    public async Task EnqueueSongAsync(int songId)
    {
        await Task.Run(() =>
        {
            var song = library.Songs.FirstOrDefault(s => s.SongId == songId);
            if (song != null)
            {
                musicPlayer.EnqueueSong(song);
            }
        });
    }

    public async Task PlayFolderAsync(string folder)
    {
        await Task.Run(() =>
        {
            var songs = library.Songs.Where(s => s.Path != null && s.Path.StartsWith(folder, StringComparison.OrdinalIgnoreCase));
            replaceQueueAndStartPlayback(songs);
        });
    }

    public async Task EnqueueFolderAsync(string folder)
    {
        await Task.Run(() =>
        {
            var songs = library.Songs.Where(s => s.Path != null && s.Path.StartsWith(folder, StringComparison.OrdinalIgnoreCase));
            foreach (var song in songs)
            {
                musicPlayer.EnqueueSong(song);
            }
        });
    }

    public async Task EnqueueFolderAsync(SongGroup songGroup) =>
        await EnqueueFolderAsync(songGroup.FolderPath);

    public async Task StopPlayingAsync()
    {
        await Task.Run(() => musicPlayer.Stop());
    }

    private void replaceQueueAndStartPlayback(IEnumerable<HomeSpeaker.Shared.Song> songs)
    {
        musicPlayer.Stop();
        musicPlayer.ClearQueue();

        using var enumerator = songs.GetEnumerator();
        if (!enumerator.MoveNext())
        {
            return;
        }

        musicPlayer.PlaySong(enumerator.Current);
        while (enumerator.MoveNext())
        {
            musicPlayer.EnqueueSong(enumerator.Current);
        }
    }

    /// <summary>
    /// Resumes whatever the player last had (a stopped song or station, or the queue), like the REST endpoint does.
    /// Returns false when it was already playing or there was nothing to resume, so the UI can say so.
    /// </summary>
    public async Task<bool> ResumePlayAsync()
    {
        var resumed = await Task.Run(() =>
        {
            if (musicPlayer.StillPlaying)
            {
                return false;
            }

            musicPlayer.ResumePlay();
            return musicPlayer.StillPlaying;
        });
        QueueChanged?.Invoke(this, EventArgs.Empty);
        return resumed;
    }

    public async Task SkipToNextAsync()
    {
        await Task.Run(() => musicPlayer.SkipToNext());
        QueueChanged?.Invoke(this, EventArgs.Empty);
    }

    // Song library
    public async Task<IEnumerable<SongViewModel>> GetAllSongsAsync()
    {
        // Wait for the first background scan so the Music page shows "Loading…" rather than an empty library.
        await library.StartLoading();
        return await Task.Run(() => library.Songs.Select(s => s.ToSongViewModel()));
    }

    public async Task<IEnumerable<SongViewModel>> GetSongsInFolder(string folder)
    {
        return await Task.Run(() =>
            library.Songs
                .Where(s => s.Path != null && s.Path.StartsWith(folder, StringComparison.OrdinalIgnoreCase))
                .Select(s => s.ToSongViewModel()));
    }

    public async Task<Dictionary<string, List<SongViewModel>>> GetSongGroups()
    {
        return await Task.Run(() =>
        {
            var groups = new Dictionary<string, List<SongViewModel>>();
            foreach (var song in library.Songs)
            {
                if (string.IsNullOrWhiteSpace(song.Path))
                {
                    continue;
                }

                var folder = getFolderFromPath(song.Path);
                if (string.IsNullOrEmpty(folder))
                {
                    continue;
                }

                if (!groups.TryGetValue(folder, out var groupSongs))
                {
                    groupSongs = new List<SongViewModel>();
                    groups[folder] = groupSongs;
                }

                groupSongs.Add(song.ToSongViewModel());
            }

            return groups;
        });
    }

    public async Task<IEnumerable<string>> GetFolders()
    {
        return await Task.Run(() =>
        {
            var folders = new HashSet<string>();
            foreach (var song in library.Songs)
            {
                if (string.IsNullOrWhiteSpace(song.Path))
                {
                    continue;
                }

                var folder = getTopLevelFolder(song.Path);
                if (!string.IsNullOrEmpty(folder))
                {
                    folders.Add(folder);
                }
            }

            return folders.AsEnumerable();
        });
    }

    private static readonly char[] pathSeparators = ['/', '\\'];

    private string? getFolderFromPath(string path)
    {
        var parts = path.Split(pathSeparators, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 1 ? string.Join("/", parts.Take(parts.Length - 1)) : null;
    }

    private string? getTopLevelFolder(string path)
    {
        var parts = path.Split(pathSeparators, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 0 ? parts[0] : null;
    }

    public async Task UpdateSongAsync(int songId, string name, string artist, string album)
    {
        library.UpdateSong(songId, name, artist, album);
        await Task.CompletedTask;
    }

    public async Task DeleteSongAsync(int songId)
    {
        await Task.Run(() => library.DeleteSong(songId));
    }

    // Playlists
    public async Task<IEnumerable<HomeSpeaker.Shared.Playlist>> GetPlaylistsAsync()
    {
        return await playlistService.GetPlaylistsAsync();
    }

    public async Task AddToPlaylistAsync(string playlistName, string songPath)
    {
        await playlistService.AppendSongToPlaylistAsync(playlistName, songPath);
    }

    public async Task RemoveFromPlaylistAsync(string playlistName, string songPath)
    {
        await playlistService.RemoveSongFromPlaylistAsync(playlistName, songPath);
    }

    /// <summary>Takes the playing song out of the playlist being played and skips it; see <see cref="PlaylistService.RemovePlayingSongAsync"/>.</summary>
    public Task<bool> RemovePlayingSongFromPlaylistAsync() => playlistService.RemovePlayingSongAsync();

    public async Task PlayPlaylistAsync(string playlistName)
    {
        await playlistService.PlayPlaylistAsync(playlistName);
    }

    public async Task RenamePlaylistAsync(string oldName, string newName)
    {
        logger.LogInformation("Renaming playlist: {OldName} -> {NewName}", oldName, newName);
        await playlistService.RenamePlaylistAsync(oldName, newName);
    }

    public async Task DeletePlaylistAsync(string playlistName)
    {
        await playlistService.DeletePlaylistAsync(playlistName);
    }

    public async Task ReorderPlaylistSongsAsync(string playlistName, List<string> songPaths)
    {
        logger.LogInformation("Reordering playlist songs: {PlaylistName}", playlistName);
        await playlistService.ReorderPlaylistSongsAsync(playlistName, songPaths);
    }

    // Radio streams
    public async Task<IEnumerable<RadioStreamViewModel>> GetRadioStreamsAsync()
    {
        using var scope = serviceProvider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MusicContext>();
        var streams = await db.RadioStreams.ToListAsync();

        var orderedStreams = RadioStreamOrdering.ByPopularity(
            streams,
            s => s.PlayCount,
            s => s.Name
        );

        return orderedStreams.Select(s => new RadioStreamViewModel
        {
            Id = s.Id,
            Name = s.Name,
            Url = s.Url,
            FaviconFileName = string.IsNullOrWhiteSpace(s.FaviconFileName) ? null : s.FaviconFileName,
            PlayCount = s.PlayCount,
            DisplayOrder = s.DisplayOrder
        });
    }

    /// <summary>
    /// The uploaded art for the saved station that is playing, or null to use a generated tile. The station is found
    /// by its stream URL first (so renaming the playing station keeps its art) and by name as a fallback.
    /// Served from RadioStreamService's cached list. It runs in its own scope so the dashboard's timer never shares
    /// a DbContext with whatever the page is doing.
    /// </summary>
    public async Task<string?> GetStationImageUrlAsync(string? streamUrl, string? streamName)
    {
        if (string.IsNullOrWhiteSpace(streamUrl) && string.IsNullOrWhiteSpace(streamName))
        {
            return null;
        }

        using var scope = serviceProvider.CreateScope();
        var streams = scope.ServiceProvider.GetRequiredService<RadioStreamService>();
        var stream = await streams.FindPlayingStreamAsync(streamUrl, streamName);
        return RadioStreamViewModel.FaviconPath(stream?.FaviconFileName);
    }

    public async Task PlayRadioStreamAsync(int streamId)
    {
        var stream = await radioStreamService.GetStreamByIdAsync(streamId);
        if (stream == null)
        {
            throw new InvalidOperationException($"Radio stream {streamId} not found");
        }

        await Task.Run(() =>
        {
            musicPlayer.Stop();
            musicPlayer.ClearQueue();
            musicPlayer.PlayStream(stream.Url, stream.Name);
        });

        await radioStreamService.IncrementPlayCountAsync(streamId);
    }

    public async Task PlayStreamAsync(string streamUri)
    {
        await Task.Run(() =>
        {
            musicPlayer.Stop();
            musicPlayer.ClearQueue();
            musicPlayer.PlayStream(streamUri);
        });
    }

    public async Task PlayYouTubeStreamAsync(string videoId, string? title)
    {
        var streamUrl = await youtubeService.GetBestAudioStreamUrlAsync(videoId);
        if (string.IsNullOrWhiteSpace(streamUrl))
        {
            throw new InvalidOperationException("Unable to resolve YouTube stream URL.");
        }

        await Task.Run(() =>
        {
            musicPlayer.Stop();
            musicPlayer.ClearQueue();
            musicPlayer.PlayStream(streamUrl, title);
        });
    }

    public Task<bool> IsFfmpegAvailableAsync() =>
        Task.FromResult(youtubeService.IsFfmpegAvailable());

    public async Task<IEnumerable<VideoDto>> SearchVideosAsync(string searchTerm)
    {
        if (string.IsNullOrWhiteSpace(searchTerm))
        {
            return Enumerable.Empty<VideoDto>();
        }

        return await youtubeService.SearchAsync(searchTerm);
    }

    public Task<YouTubeLinkContents> ResolveYouTubeLinkAsync(YouTubeLink link, CancellationToken cancellationToken = default) =>
        youtubeService.ResolveLinkAsync(link, cancellationToken);

    public async Task DeleteRadioStreamAsync(int streamId)
    {
        await radioStreamService.DeleteStreamAsync(streamId);
    }

    public async Task<RadioStreamViewModel> CreateRadioStreamAsync(string name, string url, string faviconUrl = "", string faviconFileName = "")
    {
        // RadioStreamService downloads a picked image URL (an uploaded file name wins), orders the stream and clears its cache.
        var stream = await radioStreamService.CreateStreamAsync(name, url, faviconUrl, faviconFileName);
        return toRadioStreamViewModel(stream);
    }

    public async Task<RadioStreamViewModel> UpdateRadioStreamAsync(int streamId, string name, string url, string faviconUrl = "", string faviconFileName = "")
    {
        var existing = await radioStreamService.GetStreamByIdAsync(streamId);
        if (existing == null)
        {
            throw new InvalidOperationException($"Radio stream {streamId} not found");
        }

        await radioStreamService.UpdateStreamAsync(streamId, name, url, faviconUrl, faviconFileName);
        return toRadioStreamViewModel(existing);
    }

    private static RadioStreamViewModel toRadioStreamViewModel(RadioStream stream) => new()
    {
        Id = stream.Id,
        Name = stream.Name,
        Url = stream.Url,
        FaviconFileName = string.IsNullOrWhiteSpace(stream.FaviconFileName) ? null : stream.FaviconFileName,
        PlayCount = stream.PlayCount,
        DisplayOrder = stream.DisplayOrder
    };

    // Repeat mode
    public async Task SetRepeatModeAsync(bool enabled)
    {
        await Task.Run(() => musicPlayer.RepeatMode = enabled);
    }

    public async Task<bool> GetRepeatModeAsync()
    {
        return await Task.FromResult(musicPlayer.RepeatMode);
    }

    // Sleep timer
    public async Task SetSleepTimerAsync(int minutes)
    {
        await Task.Run(() => musicPlayer.SetSleepTimer(minutes));
    }

    public async Task CancelSleepTimerAsync()
    {
        await Task.Run(() => musicPlayer.CancelSleepTimer());
    }

    public Task<(bool Active, int RemainingSeconds)> GetSleepTimerAsync()
    {
        var remaining = musicPlayer.SleepTimerRemaining;
        return Task.FromResult(remaining.HasValue
            ? (true, (int)Math.Max(0, remaining.Value.TotalSeconds))
            : (false, 0));
    }

    // Backlight toggle
    public async Task ToggleBrightness()
    {
        logger.LogWarning("ToggleBrightness called but not implemented in SSR mode");
        await Task.CompletedTask;
    }
}
