using HomeSpeaker.Server2.Telemetry;
using Microsoft.AspNetCore.Mvc;

namespace HomeSpeaker.Server2.Endpoints;

/// <summary><c>/api/homespeaker/folders/{folderPath}/...</c>: play or queue every song whose path contains the folder name.</summary>
public static class FolderEndpoints
{
    internal static void Map(RouteGroupBuilder group)
    {
        // POST /api/homespeaker/folders/{folderPath}/play
        group.MapPost("/folders/{folderPath}/play", playFolder)
            .WithName("PlayFolder")
            .WithSummary("Play all songs in a folder")
            .WithDescription("Starts playing all songs from the specified folder");

        // POST /api/homespeaker/folders/{folderPath}/enqueue
        group.MapPost("/folders/{folderPath}/enqueue", enqueueFolder)
            .WithName("EnqueueFolder")
            .WithSummary("Add folder to queue")
            .WithDescription("Adds all songs from the specified folder to the playback queue");
    }

    private static List<HomeSpeaker.Shared.Song> songsIn(Mp3Library library, string folderPath) =>
        library.Songs.Where(s => s.Path?.Contains(folderPath, StringComparison.OrdinalIgnoreCase) == true).ToList();

    private static IResult playFolder(
        [FromRoute] string folderPath,
        [FromServices] Mp3Library library,
        [FromServices] IMusicPlayer musicPlayer,
        [FromServices] ILogger<HomeSpeakerApi> logger)
    {
        using var activity = HomeSpeakerTelemetry.ActivitySource.StartActivity("PlayFolder");
        activity?.SetTag("folder_path", folderPath);

        var songs = songsIn(library, folderPath);
        if (songs.Count == 0)
        {
            return Results.NotFound($"No songs found in folder: {folderPath}");
        }

        // Play the first song and queue the rest after whatever is queued already.
        SongEndpoints.PlayAll(musicPlayer, songs, clearQueue: false);
        logger.LogInformation("Playing folder {FolderPath} with {Count} songs", folderPath, songs.Count);
        activity?.SetTag("song_count", songs.Count);
        return Results.Ok(new { Success = true, SongCount = songs.Count, Folder = folderPath });
    }

    private static IResult enqueueFolder(
        [FromRoute] string folderPath,
        [FromServices] Mp3Library library,
        [FromServices] IMusicPlayer musicPlayer,
        [FromServices] ILogger<HomeSpeakerApi> logger)
    {
        using var activity = HomeSpeakerTelemetry.ActivitySource.StartActivity("EnqueueFolder");
        activity?.SetTag("folder_path", folderPath);

        var songs = songsIn(library, folderPath);
        if (songs.Count == 0)
        {
            return Results.NotFound($"No songs found in folder: {folderPath}");
        }

        foreach (var song in songs)
        {
            musicPlayer.EnqueueSong(song);
        }

        logger.LogInformation("Enqueued folder {FolderPath} with {Count} songs", folderPath, songs.Count);
        activity?.SetTag("song_count", songs.Count);
        return Results.Ok(new { Success = true, SongCount = songs.Count, Folder = folderPath });
    }
}
