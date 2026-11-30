using HomeSpeaker.Server2.Data;
using HomeSpeaker.Server2.Services.PlayingPlaylist;
using Microsoft.EntityFrameworkCore;

namespace HomeSpeaker.Server2.Services;

public class PlaylistService
{
    private readonly IDbContextFactory<MusicContext> dbFactory;
    private readonly Mp3Library mp3Library;
    private readonly ILogger<PlaylistService> logger;
    private readonly IMusicPlayer player;
    private readonly PlayingPlaylistTracker playingPlaylist;

    // A context per call: this service lives as long as a Blazor circuit, which on a kiosk is days.
    public PlaylistService(IDbContextFactory<MusicContext> dbFactory, Mp3Library mp3Library, ILogger<PlaylistService> logger, IMusicPlayer player, PlayingPlaylistTracker playingPlaylist)
    {
        this.dbFactory = dbFactory;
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
        await using var dbContext = await dbFactory.CreateDbContextAsync();
        await dbContext.PlaylistSuggestions
            .Where(s => s.PlaylistName == playlistName && s.SongPath == path && s.Status == SuggestionStatus.Approved)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.Status, SuggestionStatus.Rejected));
        playingPlaylist.Removed(path);
        player.SkipToNext();
        return true;
    }

    public async Task<IEnumerable<Shared.Playlist>> GetPlaylistsAsync()
    {
        await using var dbContext = await dbFactory.CreateDbContextAsync();
        var dbPlaylists = await dbContext.Playlists.Include(p => p.Songs).AsNoTracking().ToListAsync();
        logger.LogInformation("Found {Count} playlists in database.", dbPlaylists.Count);

        // Performance: Build dictionary once instead of O(n) lookup for each song
        var songsByPath = songsByPathLookup();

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

    public Task AppendSongToPlaylistAsync(string playlistName, string songPath) =>
        AppendSongsToPlaylistAsync(playlistName, [songPath]);

    /// <summary>Adds the songs, in order, to the end of the playlist (made if it doesn't exist) in one save.</summary>
    public async Task AppendSongsToPlaylistAsync(string playlistName, IReadOnlyCollection<string> songPaths)
    {
        if (songPaths.Count == 0)
        {
            return;
        }

        logger.LogInformation("Adding {Count} song(s) to {Playlist} playlist, starting with {SongPath}", songPaths.Count, playlistName, songPaths.First());
        await using var dbContext = await dbFactory.CreateDbContextAsync();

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
        foreach (var songPath in songPaths)
        {
            dbContext.PlaylistItems.Add(new PlaylistItem
            {
                PlaylistId = playlist.Id,
                SongPath = songPath,
                Order = nextOrder++
            });
        }

        await dbContext.SaveChangesAsync();
    }

    public async Task RemoveSongFromPlaylistAsync(string playlistName, string songPath)
    {
        await using var dbContext = await dbFactory.CreateDbContextAsync();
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
        Playlist? playlist;
        await using (var dbContext = await dbFactory.CreateDbContextAsync())
        {
            playlist = await dbContext.Playlists.Include(p => p.Songs).AsNoTracking().FirstOrDefaultAsync(p => p.Name == playlistName);
        }

        if (playlist == null)
        {
            logger.LogWarning("Asked to play playlist {PlaylistName} but it doesn't exist.", playlistName);
            return;
        }

        logger.LogInformation("Beginning to play playlist {PlaylistName}", playlistName);
        // Performance: Build dictionary once instead of O(n) lookup for each song
        var songsByPath = songsByPathLookup();

        var pathsToPlay = playlist.Songs.OrderBy(s => s.Order).Select(s => s.SongPath);
        if (shuffleOverride)
        {
            pathsToPlay = shuffleWithArtistDistribution(playlist.Songs.Select(s => s.SongPath).ToList(), path => artistOf(songsByPath, path));
        }
        else if (playlist.AlwaysShuffle)
        {
            logger.LogInformation("Playlist {PlaylistName} has AlwaysShuffle enabled, shuffling before playing", playlistName);
            // Saves the new order and returns it, so there is nothing to reload.
            pathsToPlay = await ShufflePlaylistAsync(playlistName);
        }

        var songs = pathsToPlay
            .Select(path => songsByPath.GetValueOrDefault(path))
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

        // Smart playlists are rebuilt from play history every few hours, so removing "the playing song" from one
        // would silently come back. Don't offer it: only hand-made playlists become the playing playlist.
        if (playlist.AutoKind is null)
        {
            playingPlaylist.Started(playlistName, songs.Select(s => s.Path!));
        }
        else
        {
            playingPlaylist.Forget();
        }
    }

    public async Task RenamePlaylistAsync(string oldName, string newName)
    {
        await using var dbContext = await dbFactory.CreateDbContextAsync();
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
        await using var dbContext = await dbFactory.CreateDbContextAsync();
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
        await using var dbContext = await dbFactory.CreateDbContextAsync();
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
        await using var dbContext = await dbFactory.CreateDbContextAsync();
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
        await using var dbContext = await dbFactory.CreateDbContextAsync();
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

        // Artist-aware shuffling, looking each song's artist up once instead of scanning the library per song.
        var songsByPath = songsByPathLookup();
        var shuffledSongs = shuffleWithArtistDistribution(playlist.Songs.ToList(), item => artistOf(songsByPath, item.SongPath));

        // Update the order in the database
        for (var i = 0; i < shuffledSongs.Count; i++)
        {
            shuffledSongs[i].Order = i;
        }

        await dbContext.SaveChangesAsync();
        logger.LogInformation("Successfully shuffled {Count} songs in playlist {PlaylistName}", shuffledSongs.Count, playlistName);

        return shuffledSongs.Select(s => s.SongPath).ToList();
    }

    // Reads Mp3Library.Songs once; a duplicate path (shouldn't happen) keeps the first song rather than throwing.
    private Dictionary<string, Shared.Song> songsByPathLookup() =>
        mp3Library.Songs
            .Where(s => s.Path != null)
            .GroupBy(s => s.Path!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

    private static string artistOf(IReadOnlyDictionary<string, Shared.Song> songsByPath, string path) =>
        songsByPath.GetValueOrDefault(path)?.Artist ?? "Unknown";

    private static List<T> shuffleWithArtistDistribution<T>(List<T> items, Func<T, string> artistOf)
    {
        if (items.Count <= 1)
        {
            return items;
        }

        var random = new Random();
        var result = new List<T>();
        var remaining = new List<T>(items);

        // Start with a random song
        var firstSong = remaining[random.Next(remaining.Count)];
        result.Add(firstSong);
        remaining.Remove(firstSong);

        while (remaining.Count > 0)
        {
            var lastArtist = artistOf(result[^1]);

            // Try to find a song from a different artist
            var differentArtistSongs = remaining.Where(s => !string.Equals(artistOf(s), lastArtist, StringComparison.Ordinal)).ToList();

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
