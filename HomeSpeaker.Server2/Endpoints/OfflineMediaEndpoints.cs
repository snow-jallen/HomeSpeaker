using HomeSpeaker.Server2.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;

namespace HomeSpeaker.Server2.Endpoints;

/// <summary>
/// <c>GET /api/homespeaker/offline/media?songPath=...</c>. Which songs a device keeps offline is tracked on the device
/// itself; the server only serves the media files.
/// </summary>
public static class OfflineMediaEndpoints
{
    internal static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/offline/media", getOfflineSongMedia)
            .WithName("GetOfflineSongMedia")
            .WithSummary("Download song media")
            .WithDescription("Streams playable MP3 media for a song a mobile client wants to keep offline. Supports Range, If-None-Match and If-Modified-Since.");
    }

    private static IResult getOfflineSongMedia(
        [FromQuery] string songPath,
        HttpContext httpContext,
        [FromServices] OfflineDownloadService offlineDownloadService,
        [FromServices] ILogger<HomeSpeakerApi> logger)
    {
        var media = offlineDownloadService.GetMedia(songPath);
        if (media is null)
        {
            return Results.NotFound("Song media was not found.");
        }

        httpContext.Response.Headers[HeaderNames.CacheControl] = "private, max-age=0";

        logger.LogDebug("Serving offline media for {SongPath}", songPath);

        // Passing the validators (rather than only setting the headers) lets the framework answer 304s and If-Range.
        return Results.File(
            media.FilePath,
            media.ContentType,
            media.DownloadFileName,
            lastModified: new DateTimeOffset(DateTime.SpecifyKind(media.LastModifiedUtc, DateTimeKind.Utc)),
            entityTag: EntityTagHeaderValue.Parse(media.ETag),
            enableRangeProcessing: true);
    }
}
