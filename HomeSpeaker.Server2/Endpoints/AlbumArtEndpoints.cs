using HomeSpeaker.Server2.Services.AlbumArt;
using HomeSpeaker.Server2.Telemetry;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;
using TagFile = TagLib.File;

namespace HomeSpeaker.Server2.Endpoints;

/// <summary>
/// Embedded album art: <c>GET /api/homespeaker/songs/{id}/art</c> and <c>PUT /api/homespeaker/albums/art</c>.
/// Art is served by its real type (from its bytes) inside a sandbox, so a picture frame holding HTML or SVG can't run
/// script in the app's origin, and only a real JPEG or PNG is ever written.
/// </summary>
public static class AlbumArtEndpoints
{
    /// <summary>Keeps art from running anything even if a browser renders it as a document.</summary>
    internal const string ArtContentSecurityPolicy = "sandbox; default-src 'none'; frame-ancestors 'self'";

    private const string FoundCacheControl = "public, max-age=86400";
    private const string MissingCacheControl = "public, max-age=300";

    internal static void Map(RouteGroupBuilder group)
    {
        // GET /api/homespeaker/songs/{songId}/art
        group.MapGet("/songs/{songId:int}/art", getSongArt)
            .WithName("GetSongArt")
            .WithSummary("Get album art for a song")
            .WithDescription("Returns the embedded JPEG, PNG, GIF or WebP album art for the song; 404 when it has none (or it isn't an image)");

        // PUT /api/homespeaker/albums/art?album={name} (the iOS app sets art, so this stays open; the body is checked instead)
        group.MapPut("/albums/art", updateAlbumArt)
            .WithName("UpdateAlbumArt")
            .WithSummary("Update album art for all songs in an album")
            .WithDescription("Replaces the embedded album art for all songs in the album with the body, a JPEG or PNG of at most 5 MB (its Content-Type is ignored)");
    }

    private static IResult getSongArt(
        [FromRoute] int songId,
        HttpContext context,
        [FromServices] Mp3Library library,
        [FromServices] ILogger<HomeSpeakerApi> logger)
    {
        var song = library.Songs.FirstOrDefault(s => s.SongId == songId);
        if (song?.Path == null)
        {
            return missing(context, $"Song with ID {songId} not found");
        }

        var file = new FileInfo(song.Path);
        if (!file.Exists)
        {
            return missing(context, "No album art available");
        }

        // The art lives in the file, so the file's size and write time identify it.
        var etag = new EntityTagHeaderValue($"\"{file.Length:x}-{file.LastWriteTimeUtc.Ticks:x}\"");
        var lastModified = new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero);
        context.Response.Headers.CacheControl = FoundCacheControl;
        if (context.Request.GetTypedHeaders().IfNoneMatch.Any(tag => tag.Equals(EntityTagHeaderValue.Any) || tag.Compare(etag, useStrongComparison: false)))
        {
            context.Response.Headers.ETag = etag.ToString();
            return Results.StatusCode(StatusCodes.Status304NotModified);
        }

        byte[]? data;
        try
        {
            using var tagFile = TagFile.Create(song.Path);
            data = tagFile.Tag.Pictures?.FirstOrDefault()?.Data?.Data;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to read album art for song {SongId}", songId);
            return missing(context, "No album art available");
        }

        // The picture frame's MIME type is whatever wrote the tag said; trust only the bytes.
        var mimeType = data is null ? null : ImageSignature.DetectMimeType(data);
        if (data is null || mimeType is null)
        {
            logger.LogDebug("Song {SongId} has no servable album art", songId);
            return missing(context, "No album art found for this song");
        }

        context.Response.Headers.ContentSecurityPolicy = ArtContentSecurityPolicy;
        context.Response.Headers.XContentTypeOptions = "nosniff";
        return Results.File(data, mimeType, lastModified: lastModified, entityTag: etag);
    }

    private static IResult missing(HttpContext context, string message)
    {
        context.Response.Headers.CacheControl = MissingCacheControl;
        return Results.NotFound(message);
    }

    private static async Task<IResult> updateAlbumArt(
        [FromQuery] string album,
        HttpRequest httpRequest,
        [FromServices] Mp3Library library,
        [FromServices] ILogger<HomeSpeakerApi> logger)
    {
        using var activity = HomeSpeakerTelemetry.ActivitySource.StartActivity("UpdateAlbumArt");
        activity?.SetTag("album", album);

        if (httpRequest.ContentLength > AlbumArtDownloader.MaxBytes)
        {
            return Results.Problem($"The image must be at most {AlbumArtDownloader.MaxBytes / (1024 * 1024)} MB.", statusCode: StatusCodes.Status413PayloadTooLarge);
        }

        // A chunked body with no Content-Length is cut off at the cap too (FromUploadAsync also stops reading there).
        if (httpRequest.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } bodySize)
        {
            bodySize.MaxRequestBodySize = AlbumArtDownloader.MaxBytes + 1;
        }

        var songs = library.Songs
            .Where(s => string.Equals(s.Album, album, StringComparison.OrdinalIgnoreCase) && s.Path != null)
            .ToList();
        if (songs.Count == 0)
        {
            return Results.NotFound($"No songs found for album: {album}");
        }

        AlbumArtImage image;
        try
        {
            image = await AlbumArtImage.FromUploadAsync(httpRequest.Body, httpRequest.HttpContext.RequestAborted);
        }
        catch (AlbumArtDownloadException ex)
        {
            // Our own wording ("That image is over 5 MB.", "That file isn't a JPEG or PNG image.").
            return Results.BadRequest(ex.Message);
        }

        var updated = 0;
        foreach (var song in songs)
        {
            try
            {
                AlbumArtTags.EmbedFrontCover(song.Path!, image);
                updated++;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to update album art for {Path}", song.Path);
            }
        }

        library.MarkDirty("album-art-updated");
        logger.LogInformation("Updated album art for {Updated}/{Total} songs in album {Album}", updated, songs.Count, album);
        return Results.Ok(new { Success = true, SongsUpdated = updated, Album = album });
    }
}
