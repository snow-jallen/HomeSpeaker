using HomeSpeaker.Server2.Services;
using HomeSpeaker.Server2.Telemetry;
using HomeSpeaker.Shared;
using Microsoft.AspNetCore.Mvc;

namespace HomeSpeaker.Server2.Endpoints;

/// <summary><c>/api/homespeaker/songs/...</c>: the library, tag edits, and playing or queueing songs, artists and albums.</summary>
public static class SongEndpoints
{
    internal static void Map(RouteGroupBuilder group)
    {
        // GET /api/homespeaker/songs?folder={folder}
        group.MapGet("/songs", getSongs)
            .WithName("GetSongs")
            .WithSummary("Get all songs or songs from a specific folder")
            .WithDescription("Returns a list of all songs in the library, optionally filtered by folder path");

        // PUT /api/homespeaker/songs/{songId} (the iOS app edits tags, so this stays open)
        group.MapPut("/songs/{songId:int}", updateSong)
            .WithName("UpdateSong")
            .WithSummary("Update song metadata")
            .WithDescription("Updates the name, artist, and album information for a song");

        // DELETE /api/homespeaker/songs/{songId}
        group.MapDelete("/songs/{songId:int}", deleteSong)
            .WithName("DeleteSong")
            .WithSummary("Delete a song")
            .WithDescription("Moves the song's file out of the library (soft delete). Admin only.")
            .RequireAuthorization(HomeSpeakerApi.AdminPolicy);

        // POST /api/homespeaker/songs/{songId}/play
        group.MapPost("/songs/{songId:int}/play", playSong)
            .WithName("PlaySong")
            .WithSummary("Play a specific song")
            .WithDescription("Starts playing the specified song immediately");

        // POST /api/homespeaker/songs/{songId}/enqueue
        group.MapPost("/songs/{songId:int}/enqueue", enqueueSong)
            .WithName("EnqueueSong")
            .WithSummary("Add song to queue")
            .WithDescription("Adds the specified song to the playback queue");

        // POST /api/homespeaker/songs/enqueue-by-artist?artist={name}
        group.MapPost("/songs/enqueue-by-artist", enqueueByArtist)
            .WithName("EnqueueByArtist")
            .WithSummary("Add all songs by an artist to queue")
            .WithDescription("Adds all songs matching the given artist to the playback queue");

        // POST /api/homespeaker/songs/play-by-artist?artist={name}
        group.MapPost("/songs/play-by-artist", playByArtist)
            .WithName("PlayByArtist")
            .WithSummary("Play all songs by an artist")
            .WithDescription("Clears the queue and plays all songs matching the given artist");

        // POST /api/homespeaker/songs/enqueue-by-album?album={name}
        group.MapPost("/songs/enqueue-by-album", enqueueByAlbum)
            .WithName("EnqueueByAlbum")
            .WithSummary("Add all songs from an album to queue")
            .WithDescription("Adds all songs matching the given album to the playback queue");

        // POST /api/homespeaker/songs/play-by-album?album={name}
        group.MapPost("/songs/play-by-album", playByAlbum)
            .WithName("PlayByAlbum")
            .WithSummary("Play all songs from an album")
            .WithDescription("Clears the queue and plays all songs matching the given album");
    }

    /// <summary>Plays the first song now and queues the rest after it, replacing the queue.</summary>
    internal static void PlayAll(IMusicPlayer musicPlayer, IReadOnlyList<Song> songs, bool clearQueue)
    {
        if (clearQueue)
        {
            musicPlayer.ClearQueue();
        }

        musicPlayer.PlaySong(songs[0]);
        foreach (var song in songs.Skip(1))
        {
            musicPlayer.EnqueueSong(song);
        }
    }

    private static Song? findSong(Mp3Library library, int songId) =>
        library.Songs.FirstOrDefault(s => s.SongId == songId);

    private static IResult getSongs(
        [FromServices] Mp3Library library,
        [FromServices] ILogger<HomeSpeakerApi> logger,
        [FromQuery] string? folder = null)
    {
        using var activity = HomeSpeakerTelemetry.ActivitySource.StartActivity("GetSongs");
        activity?.SetTag("folder", folder ?? "all");

        var songs = library.Songs;
        if (!string.IsNullOrEmpty(folder))
        {
            songs = songs.Where(s => s.Path?.Contains(folder, StringComparison.OrdinalIgnoreCase) == true);
        }

        var songList = songs.ToList();
        logger.LogDebug("Found {Count} songs (folder filter: {Folder})", songList.Count, folder ?? "all");
        activity?.SetTag("song_count", songList.Count);
        return Results.Ok(songList);
    }

    private static IResult updateSong(
        [FromRoute] int songId,
        [FromBody] UpdateSongRequest request,
        [FromServices] Mp3Library library,
        [FromServices] ITagParser tagParser,
        [FromServices] ILogger<HomeSpeakerApi> logger)
    {
        using var activity = HomeSpeakerTelemetry.ActivitySource.StartActivity("UpdateSong");
        activity?.SetTag("song_id", songId);

        var song = findSong(library, songId);
        if (song?.Path == null)
        {
            return Results.NotFound($"Song with ID {songId} not found");
        }

        logger.LogInformation("Updating song {SongId} ({Path}) with name: {Name}, artist: {Artist}, album: {Album}",
            songId, song.Path, request.Name, request.Artist, request.Album);

        tagParser.UpdateSongTags(song.Path, request.Name, request.Artist, request.Album);
        library.MarkDirty("song-tags-updated");
        return Results.Ok();
    }

    private static async Task<IResult> deleteSong(
        [FromRoute] int songId,
        [FromServices] Mp3Library library,
        [FromServices] HomeSpeakerService homeSpeakerService,
        [FromServices] ILogger<HomeSpeakerApi> logger)
    {
        using var activity = HomeSpeakerTelemetry.ActivitySource.StartActivity("DeleteSong");
        activity?.SetTag("song_id", songId);

        var song = findSong(library, songId);
        if (song?.Path == null)
        {
            return Results.NotFound($"Song with ID {songId} not found");
        }

        // The same delete the web UI does: the file is moved aside (soft delete) and the library rescans.
        await homeSpeakerService.DeleteSongAsync(songId);
        logger.LogInformation("Deleted song {SongId} ({Path}) through the API", songId, song.Path);
        return Results.Ok();
    }

    private static IResult playSong(
        [FromRoute] int songId,
        [FromServices] Mp3Library library,
        [FromServices] IMusicPlayer musicPlayer,
        [FromServices] ILogger<HomeSpeakerApi> logger)
    {
        using var activity = HomeSpeakerTelemetry.ActivitySource.StartActivity("PlaySong");
        activity?.SetTag("song_id", songId);

        var song = findSong(library, songId);
        if (song == null)
        {
            logger.LogDebug("Song {SongId} not found", songId);
            return Results.NotFound($"Song with ID {songId} not found");
        }

        musicPlayer.PlaySong(song);
        logger.LogInformation("Playing song {SongId}: {SongName}", songId, song.Name);
        activity?.SetTag("song_name", song.Name);
        return Results.Ok(new { Success = true, Song = song.Name });
    }

    private static IResult enqueueSong(
        [FromRoute] int songId,
        [FromServices] Mp3Library library,
        [FromServices] IMusicPlayer musicPlayer,
        [FromServices] ILogger<HomeSpeakerApi> logger)
    {
        using var activity = HomeSpeakerTelemetry.ActivitySource.StartActivity("EnqueueSong");
        activity?.SetTag("song_id", songId);

        var song = findSong(library, songId);
        if (song == null)
        {
            logger.LogDebug("Song {SongId} not found", songId);
            return Results.NotFound($"Song with ID {songId} not found");
        }

        musicPlayer.EnqueueSong(song);
        logger.LogInformation("Enqueued song {SongId}: {SongName}", songId, song.Name);
        activity?.SetTag("song_name", song.Name);
        return Results.Ok(new { Success = true, Song = song.Name });
    }

    private static List<Song> songsByArtist(Mp3Library library, string artist) =>
        library.Songs
            .Where(s => string.Equals(s.Artist, artist, StringComparison.OrdinalIgnoreCase))
            .OrderBy(s => s.Album).ThenBy(s => s.Name)
            .ToList();

    private static List<Song> songsByAlbum(Mp3Library library, string album) =>
        library.Songs
            .Where(s => string.Equals(s.Album, album, StringComparison.OrdinalIgnoreCase))
            .OrderBy(s => s.Name)
            .ToList();

    private static IResult enqueueByArtist(
        [FromQuery] string artist,
        [FromServices] Mp3Library library,
        [FromServices] IMusicPlayer musicPlayer,
        [FromServices] ILogger<HomeSpeakerApi> logger)
    {
        using var activity = HomeSpeakerTelemetry.ActivitySource.StartActivity("EnqueueByArtist");
        activity?.SetTag("artist", artist);

        var songs = songsByArtist(library, artist);
        if (songs.Count == 0)
        {
            return Results.NotFound($"No songs found for artist: {artist}");
        }

        foreach (var song in songs)
        {
            musicPlayer.EnqueueSong(song);
        }

        logger.LogInformation("Enqueued {Count} songs by artist {Artist}", songs.Count, artist);
        return Results.Ok(new { Success = true, SongCount = songs.Count, Artist = artist });
    }

    private static IResult playByArtist(
        [FromQuery] string artist,
        [FromServices] Mp3Library library,
        [FromServices] IMusicPlayer musicPlayer,
        [FromServices] ILogger<HomeSpeakerApi> logger)
    {
        using var activity = HomeSpeakerTelemetry.ActivitySource.StartActivity("PlayByArtist");
        activity?.SetTag("artist", artist);

        var songs = songsByArtist(library, artist);
        if (songs.Count == 0)
        {
            return Results.NotFound($"No songs found for artist: {artist}");
        }

        PlayAll(musicPlayer, songs, clearQueue: true);
        logger.LogInformation("Playing {Count} songs by artist {Artist}", songs.Count, artist);
        return Results.Ok(new { Success = true, SongCount = songs.Count, Artist = artist });
    }

    private static IResult enqueueByAlbum(
        [FromQuery] string album,
        [FromServices] Mp3Library library,
        [FromServices] IMusicPlayer musicPlayer,
        [FromServices] ILogger<HomeSpeakerApi> logger)
    {
        using var activity = HomeSpeakerTelemetry.ActivitySource.StartActivity("EnqueueByAlbum");
        activity?.SetTag("album", album);

        var songs = songsByAlbum(library, album);
        if (songs.Count == 0)
        {
            return Results.NotFound($"No songs found for album: {album}");
        }

        foreach (var song in songs)
        {
            musicPlayer.EnqueueSong(song);
        }

        logger.LogInformation("Enqueued {Count} songs from album {Album}", songs.Count, album);
        return Results.Ok(new { Success = true, SongCount = songs.Count, Album = album });
    }

    private static IResult playByAlbum(
        [FromQuery] string album,
        [FromServices] Mp3Library library,
        [FromServices] IMusicPlayer musicPlayer,
        [FromServices] ILogger<HomeSpeakerApi> logger)
    {
        using var activity = HomeSpeakerTelemetry.ActivitySource.StartActivity("PlayByAlbum");
        activity?.SetTag("album", album);

        var songs = songsByAlbum(library, album);
        if (songs.Count == 0)
        {
            return Results.NotFound($"No songs found for album: {album}");
        }

        PlayAll(musicPlayer, songs, clearQueue: true);
        logger.LogInformation("Playing {Count} songs from album {Album}", songs.Count, album);
        return Results.Ok(new { Success = true, SongCount = songs.Count, Album = album });
    }

    public record UpdateSongRequest(string Name, string Artist, string Album);
}
