using HomeSpeaker.Server2.Data;
using HomeSpeaker.Server2.Services.PlayingPlaylist;
using Microsoft.EntityFrameworkCore;

namespace HomeSpeaker.Server2.Services;

public class PlaylistService
{
    private readonly MusicContext dbContext;
    private readonly Mp3Library mp3Library;
    private readonly ILogger<PlaylistService> logger;
    private readonly IMusicPlayer player;
    private readonly PlayingPlaylistTracker playingPlaylist;

    public PlaylistService(MusicContext dbContext, Mp3Library mp3Library, ILogger<PlaylistService> logger, IMusicPlayer player, PlayingPlaylistTracker playingPlaylist)
    {
        this.dbContext = dbContext;
        this.mp3Library = mp3Library;
        this.logger = logger;
        this.player = player;
        this.playingPlaylist = playingPlaylist;
    }

    /// <summary>The playlist the playing song came from, when a playlist is being played; else null.</summary>
    public string? PlayingPlaylistName => playingPlaylist.PlaylistFor(player.Status.CurrentSong);

    /// <summary>
    /// Takes the playing song out of the playlist it's being played from and skips to the next song. An approved
    /// suggestion for it becomes rejected, so the suggestions page doesn't offer it again. False when no playlist is playing.
    /// </summary>
    public async Task<bool> RemovePlayingSongAsync()
    {
        var song = player.Status.CurrentSong;
        if (playingPlaylist.PlaylistFor(song) is not { } playlistName || song?.Path is not { } path)
        {
            return false;
        }

        await RemoveSongFromPlaylistAsync(playlistName, path);
        await dbContext.PlaylistSuggestions
            .Where(s => s.PlaylistName == playlistName && s.SongPath == path && s.Status == SuggestionStatus.Approved)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.Status, SuggestionStatus.Rejected));
        playingPlaylist.Removed(path);
        player.SkipToNext();
        return true;
    }
    private Shared.Song? findSong(PlaylistItem item) => mp3Library.Songs.Where(s => s.Path == item.SongPath).FirstOrDefault();

    public async Task<IEnumerable<Shared.Playlist>> GetPlaylistsAsync()
    {
        var dbPlaylists = await dbContext.Playlists.Include(p => p.Songs).AsNoTracking().ToListAsync();
        logger.LogInformation("Found {Count} playlists in database.", dbPlaylists.Count);

        // Performance: Build dictionary once instead of O(n) lookup for each song
        var songsByPath = mp3Library.Songs.Where(s => s.Path != null).ToDictionary(s => s.Path!, s => s);

        return dbPlaylists.Select(p => new Shared.Playlist(
            p.Name,
            p.AlwaysShuffle,
            p.Songs.OrderBy(s => s.Order)
                   .Select(i => songsByPath.GetValueOrDefault(i.SongPath))
                   .OfType<Shared.Song>())
        {
            AutoKind = p.AutoKind,
        });
    }

    public async Task AppendSongToPlaylistAsync(string playlistName, string songPath)
    {
        logger.LogInformation("Adding {SongPath} to {Playlist} playlist", songPath, playlistName);

        var playlist = await dbContext.Playlists.FirstOrDefaultAsync(p => p.Name == playlistName);
        if (playlist == null)
        {
            playlist = new Playlist
            {
                Name = playlistName
            };
            await dbContext.Playlists.AddAsync(playlist);
            await dbContext.SaveChangesAsync();
        }

        // playlist.Songs isn't loaded here, so ask the database where the end of the list is.
        var nextOrder = await dbContext.PlaylistItems
            .Where(i => i.PlaylistId == playlist.Id)
            .Select(i => (int?)i.Order)
            .MaxAsync() is int last ? last + 1 : 0;
        var playlistItem = new PlaylistItem
        {
            PlaylistId = playlist.Id,
            SongPath = songPath,
            Order = nextOrder
        };
        await dbContext.PlaylistItems.AddAsync(playlistItem);
        await dbContext.SaveChangesAsync();
    }

    public async Task RemoveSongFromPlaylistAsync(string playlistName, string songPath)
    {
        var playlist = await dbContext.Playlists.FirstOrDefaultAsync(p => p.Name == playlistName);
        if (playlist == null)
        {
            logger.LogWarning("User tried to remove {Song} from {Playlist} but that playlist doesn't exist.", songPath, playlistName);
            return;
        }

        var playlistItem = await dbContext.PlaylistItems.FirstOrDefaultAsync(i => i.PlaylistId == playlist.Id && i.SongPath == songPath);
        if (playlistItem == null)
        {
            logger.LogWarning("User tried to remove {Song} from {Playlist} but that song isn't in that playlist.", songPath, playlistName);
            return;
        }

        logger.LogInformation("Removing {Song} from {Playlist}", songPath, playlistName);
        dbContext.PlaylistItems.Remove(playlistItem);
        await dbContext.SaveChangesAsync();
    }

    public async Task PlayPlaylistAsync(string playlistName, bool shuffleOverride = false)
    {
        var playlist = await dbContext.Playlists.Include(p => p.Songs).AsNoTracking().FirstOrDefaultAsync(p => p.Name == playlistName);
        if (playlist == null)
        {
            logger.LogWarning("Asked to play playlist {PlaylistName} but it doesn't exist.", playlistName);
            return;
        }

        logger.LogInformation("Beginning to play playlist {PlaylistName}", playlistName);
        // Performance: Build dictionary once instead of O(n) lookup for each song
        var songsByPath = mp3Library.Songs.Where(s => s.Path != null).ToDictionary(s => s.Path!, s => s);

        IEnumerable<PlaylistItem> songsToPlay = playlist.Songs.OrderBy(s => s.Order);
        if (shuffleOverride)
        {
            songsToPlay = shufflePlaylistItems(playlist.Songs);
        }
        else if (playlist.AlwaysShuffle)
        {
            logger.LogInformation("Playlist {PlaylistName} has AlwaysShuffle enabled, shuffling before playing", playlistName);
            await ShufflePlaylistAsync(playlistName);
            // Reload playlist to get shuffled order
            playlist = await dbContext.Playlists.Include(p => p.Songs).FirstOrDefaultAsync(p => p.Name == playlistName);
            songsToPlay = playlist!.Songs.OrderBy(s => s.Order);
        }

        var songs = songsToPlay
            .Select(item => songsByPath.GetValueOrDefault(item.SongPath))
            .OfType<Shared.Song>()
            .ToList();
        if (songs.Count == 0)
        {
            logger.LogWarning("Playlist {PlaylistName} has no songs in the library, leaving playback alone.", playlistName);
            return;
        }

        // Playing a playlist replaces whatever is playing and queued, rather than adding to it.
        player.Stop();
        player.ClearQueue();
        player.PlaySong(songs[0]);
        foreach (var song in songs.Skip(1))
        {
            player.EnqueueSong(song);
        }

        playingPlaylist.Started(playlistName, songs.Select(s => s.Path!));
    }

    public async Task RenamePlaylistAsync(string oldName, string newName)
    {
        if (string.IsNullOrWhiteSpace(newName))
        {
            logger.LogWarning("Attempted to rename playlist {OldName} to an empty name.", oldName);
            return;
        }

        var playlist = await dbContext.Playlists.FirstOrDefaultAsync(p => p.Name == oldName);
        if (playlist == null)
        {
            logger.LogWarning("Asked to rename playlist {OldName} but it doesn't exist.", oldName);
            return;
        }

        // Check if a playlist with the new name already exists
        var existingPlaylist = await dbContext.Playlists.FirstOrDefaultAsync(p => p.Name == newName);
        if (existingPlaylist != null)
        {
            logger.LogWarning("Cannot rename playlist {OldName} to {NewName} because a playlist with that name already exists.", oldName, newName);
            return;
        }

        logger.LogInformation("Renaming playlist from {OldName} to {NewName}", oldName, newName);
        playlist.Name = newName;
        await dbContext.SaveChangesAsync();
    }

    public async Task DeletePlaylistAsync(string playlistName)
    {
        var playlist = await dbContext.Playlists.Include(p => p.Songs).FirstOrDefaultAsync(p => p.Name == playlistName);
        if (playlist == null)
        {
            logger.LogWarning("Asked to delete playlist {PlaylistName} but it doesn't exist.", playlistName);
            return;
        }

        logger.LogInformation("Deleting playlist {PlaylistName} with {SongCount} songs", playlistName, playlist.Songs.Count);

        // Remove all songs from the playlist first
        dbContext.PlaylistItems.RemoveRange(playlist.Songs);

        // Remove the playlist itself
        dbContext.Playlists.Remove(playlist);

        await dbContext.SaveChangesAsync();
    }

    public async Task ReorderPlaylistSongsAsync(string playlistName, IEnumerable<string> songPathsInNewOrder)
    {
        var playlist = await dbContext.Playlists.Include(p => p.Songs).FirstOrDefaultAsync(p => p.Name == playlistName);
        if (playlist == null)
        {
            logger.LogWarning("Asked to reorder songs in playlist {PlaylistName} but it doesn't exist.", playlistName);
            return;
        }

        var songPathsList = songPathsInNewOrder.ToList();
        logger.LogInformation("Reordering {SongCount} songs in playlist {PlaylistName}", songPathsList.Count, playlistName);

        // Performance: Build dictionary for O(1) lookup instead of O(n²) nested loop
        var songsByPath = playlist.Songs.ToDictionary(s => s.SongPath, s => s);

        for (var i = 0; i < songPathsList.Count; i++)
        {
            var songPath = songPathsList[i];
            if (songsByPath.TryGetValue(songPath, out var playlistItem))
            {
                playlistItem.Order = i;
            }
        }

        await dbContext.SaveChangesAsync();
        logger.LogInformation("Successfully reordered songs in playlist {PlaylistName}", playlistName);
    }

    public async Task SetPlaylistAlwaysShuffleAsync(string playlistName, bool alwaysShuffle)
    {
        var playlist = await dbContext.Playlists.FirstOrDefaultAsync(p => p.Name == playlistName);
        if (playlist == null)
        {
            logger.LogWarning("Asked to set AlwaysShuffle for playlist {PlaylistName} but it doesn't exist.", playlistName);
            return;
        }

        logger.LogInformation("Setting AlwaysShuffle to {AlwaysShuffle} for playlist {PlaylistName}", alwaysShuffle, playlistName);
        playlist.AlwaysShuffle = alwaysShuffle;
        await dbContext.SaveChangesAsync();
    }

    public async Task<IEnumerable<string>> ShufflePlaylistAsync(string playlistName)
    {
        var playlist = await dbContext.Playlists.Include(p => p.Songs).FirstOrDefaultAsync(p => p.Name == playlistName);
        if (playlist == null)
        {
            logger.LogWarning("Asked to shuffle playlist {PlaylistName} but it doesn't exist.", playlistName);
            return Enumerable.Empty<string>();
        }

        if (playlist.Songs.Count <= 1)
        {
            logger.LogInformation("Playlist {PlaylistName} has {Count} songs, no need to shuffle", playlistName, playlist.Songs.Count);
            return playlist.Songs.Select(s => s.SongPath).ToList();
        }

        // Get songs with their artist information for smart shuffling
        var songsWithArtists = playlist.Songs.Select(item =>
        {
            var song = mp3Library.Songs.FirstOrDefault(s => s.Path == item.SongPath);
            return new { Item = item, Artist = song?.Artist ?? "Unknown" };
        }).ToList();

        // Implement artist-aware shuffling
        var shuffledSongs = shuffleWithArtistDistribution(songsWithArtists);

        // Update the order in the database
        for (var i = 0; i < shuffledSongs.Count; i++)
        {
            shuffledSongs[i].Item.Order = i;
        }

        await dbContext.SaveChangesAsync();
        logger.LogInformation("Successfully shuffled {Count} songs in playlist {PlaylistName}", shuffledSongs.Count, playlistName);

        return shuffledSongs.Select(s => s.Item.SongPath).ToList();
    }

    private IReadOnlyList<PlaylistItem> shufflePlaylistItems(IEnumerable<PlaylistItem> playlistItems)
    {
        var songsWithArtists = playlistItems.Select(item =>
        {
            var song = mp3Library.Songs.FirstOrDefault(s => s.Path == item.SongPath);
            return new { Item = item, Artist = song?.Artist ?? "Unknown" };
        }).ToList();

        return shuffleWithArtistDistribution(songsWithArtists)
            .Select(song => song.Item)
            .ToList();
    }

    private List<T> shuffleWithArtistDistribution<T>(List<T> items) where T : class
    {
        if (items.Count <= 1)
        {
            return items;
        }

        var random = new Random();
        var result = new List<T>();
        var remaining = new List<T>(items);

        // Helper function to get artist for an item
        static string GetArtist(T item)
        {
            var artistProp = item.GetType().GetProperty("Artist");
            return artistProp?.GetValue(item)?.ToString() ?? "Unknown";
        }

        // Start with a random song
        var firstSong = remaining[random.Next(remaining.Count)];
        result.Add(firstSong);
        remaining.Remove(firstSong);

        while (remaining.Count > 0)
        {
            var lastArtist = GetArtist(result.Last());

            // Try to find a song from a different artist
            var differentArtistSongs = remaining.Where(s => GetArtist(s) != lastArtist).ToList();

            T nextSong;
            if (differentArtistSongs.Any())
            {
                // Pick randomly from songs with different artists
                nextSong = differentArtistSongs[random.Next(differentArtistSongs.Count)];
            }
            else
            {
                // If all remaining songs are from the same artist, pick randomly
                nextSong = remaining[random.Next(remaining.Count)];
            }

            result.Add(nextSong);
            remaining.Remove(nextSong);
        }

        return result;
    }
}
