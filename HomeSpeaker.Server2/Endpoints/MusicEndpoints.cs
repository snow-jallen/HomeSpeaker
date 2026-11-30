using HomeSpeaker.Server2.Services.PlayHistory;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;

namespace HomeSpeaker.Server2.Endpoints;

/// <summary>
/// <c>/api/music/...</c>: song files for browser and iOS playback, and the recently played list.
/// </summary>
public static class MusicEndpoints
{
    public static IEndpointRouteBuilder MapMusicApi(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/music").WithTags("Music");

        // GET /api/music/recently-played?limit=20 (1-200)
        group.MapGet("/recently-played", getRecentlyPlayed)
            .WithName("GetRecentlyPlayed")
            .WithSummary("Recently played songs, newest first")
            .WithDescription("Songs the speaker played, newest first, with when each was played (playedAt, UTC). limit is clamped to 1-200.");

        // GET /api/music/{songId}
        group.MapGet("/{songId:int}", streamSong)
            .WithName("StreamSong")
            .WithSummary("Stream a song file")
            .WithDescription("Serves the song's audio file with Range (seeking), ETag and Last-Modified support.");

        return app;
    }

    private static async Task<IResult> getRecentlyPlayed(
        [FromServices] RecentlyPlayedService recentlyPlayed,
        CancellationToken cancellationToken,
        [FromQuery] int limit = 20) =>
        Results.Ok(await recentlyPlayed.GetAsync(limit, cancellationToken));

    private static IResult streamSong(
        [FromRoute] int songId,
        [FromServices] Mp3Library library,
        [FromServices] ILogger<HomeSpeakerApi> logger)
    {
        var song = library.Songs.FirstOrDefault(s => s.SongId == songId);
        if (song?.Path == null)
        {
            return Results.NotFound($"Song with ID {songId} not found");
        }

        var fileInfo = new FileInfo(song.Path);
        if (!fileInfo.Exists)
        {
            logger.LogWarning("Music file not found on disk: {Path}", song.Path);
            return Results.NotFound($"Music file for song {songId} not found");
        }

        logger.LogDebug("Streaming song {SongId} from {Path}", songId, song.Path);
        var mimeType = fileInfo.Extension.ToLowerInvariant() switch
        {
            ".mp3" => "audio/mpeg",
            ".wav" => "audio/wav",
            ".flac" => "audio/flac",
            ".m4a" => "audio/mp4",
            _ => "application/octet-stream",
        };

        // Range requests (audio seeking) and the conditional headers are handled, and validated, by the framework.
        return Results.File(
            fileInfo.FullName,
            mimeType,
            lastModified: new DateTimeOffset(fileInfo.LastWriteTimeUtc, TimeSpan.Zero),
            entityTag: new EntityTagHeaderValue($"\"{fileInfo.Length:x}-{fileInfo.LastWriteTimeUtc.Ticks:x}\""),
            enableRangeProcessing: true);
    }
}
