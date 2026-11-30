using HomeSpeaker.Server2.Services;
using HomeSpeaker.Server2.Services.YouTube;
using HomeSpeaker.Server2.Telemetry;
using Microsoft.AspNetCore.Mvc;
using YoutubeExplode.Exceptions;
using YoutubeExplode.Videos;

namespace HomeSpeaker.Server2.Endpoints;

/// <summary>
/// <c>/api/homespeaker/youtube/...</c>: search, stream and download YouTube audio. The iOS app searches, streams and
/// caches single videos; downloading whole links (playlists) into the library is admin-only.
/// </summary>
public static class YouTubeEndpoints
{
    internal static void Map(RouteGroupBuilder group)
    {
        // GET /api/homespeaker/youtube/search?q={searchTerm}
        group.MapGet("/youtube/search", searchVideo)
            .WithName("SearchVideo")
            .WithSummary("Search YouTube videos")
            .WithDescription("Searches YouTube for videos matching the search term");

        // GET /api/homespeaker/youtube/ffmpeg-status
        group.MapGet("/youtube/ffmpeg-status", getFfmpegStatus)
            .WithName("GetFfmpegStatus")
            .WithSummary("Check if ffmpeg is available")
            .WithDescription("Returns whether ffmpeg is installed and accessible on the server");

        // POST /api/homespeaker/youtube/{videoId}/play
        group.MapPost("/youtube/{videoId}/play", playYouTubeStream)
            .WithName("PlayYouTubeStream")
            .WithSummary("Stream a YouTube video for immediate playback")
            .WithDescription("Resolves the best audio stream URL for the video and starts playback immediately; 400 for an invalid video id");

        // POST /api/homespeaker/youtube/cache
        group.MapPost("/youtube/cache", cacheVideo)
            .WithName("CacheVideo")
            .WithSummary("Cache a YouTube video")
            .WithDescription("Queues one video for download into the library as an MP3; 400 for an invalid video id");

        // POST /api/homespeaker/youtube/download  { "url": "https://www.youtube.com/playlist?list=..." }
        group.MapPost("/youtube/download", downloadYouTubeLink)
            .WithName("DownloadYouTubeLink")
            .WithSummary("Download a YouTube video or playlist link")
            .WithDescription("Queues the linked video, or every video on the linked playlist, for download into the library. Admin only.")
            .RequireAuthorization(HomeSpeakerApi.AdminPolicy);

        // GET /api/homespeaker/youtube/downloads
        group.MapGet("/youtube/downloads", getYouTubeDownloads)
            .WithName("GetYouTubeDownloads")
            .WithSummary("YouTube download queue")
            .WithDescription("Lists queued, running and recently finished YouTube downloads");
    }

    private static IResult invalidVideoId() =>
        Results.ValidationProblem(new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["videoId"] = ["Not a YouTube video id."],
        });

    private static async Task<IResult> searchVideo(
        [FromQuery] string q,
        [FromServices] YoutubeService youtubeService,
        [FromServices] ILogger<HomeSpeakerApi> logger)
    {
        using var activity = HomeSpeakerTelemetry.ActivitySource.StartActivity("SearchVideo");
        activity?.SetTag("search_term", q);

        if (string.IsNullOrWhiteSpace(q))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["q"] = ["A search term is required."],
            });
        }

        var videoList = (await youtubeService.SearchAsync(q)).ToList();
        logger.LogDebug("Found {Count} YouTube results for: {SearchTerm}", videoList.Count, q);
        activity?.SetTag("result_count", videoList.Count);
        return Results.Ok(videoList);
    }

    private static IResult getFfmpegStatus([FromServices] YoutubeService youtubeService) =>
        Results.Ok(new { Available = youtubeService.IsFfmpegAvailable() });

    private static async Task<IResult> playYouTubeStream(
        [FromRoute] string videoId,
        [FromQuery] string? title,
        [FromServices] YoutubeService youtubeService,
        [FromServices] IMusicPlayer musicPlayer,
        [FromServices] ILogger<HomeSpeakerApi> logger)
    {
        using var activity = HomeSpeakerTelemetry.ActivitySource.StartActivity("PlayYouTubeStream");
        activity?.SetTag("video_id", videoId);

        if (VideoId.TryParse(videoId) is not { } id)
        {
            return invalidVideoId();
        }

        string? streamUrl;
        try
        {
            streamUrl = await youtubeService.GetBestAudioStreamUrlAsync(id.Value);
        }
        catch (YoutubeExplodeException ex)
        {
            // Unavailable, private or age-restricted videos; the details stay in the log.
            logger.LogWarning(ex, "YouTube would not stream video {VideoId}", id.Value);
            return Results.Problem("YouTube would not stream that video.", statusCode: StatusCodes.Status502BadGateway);
        }

        if (streamUrl is null)
        {
            return Results.NotFound("No audio stream available for this video");
        }

        musicPlayer.PlayStream(streamUrl, title);
        logger.LogInformation("Streaming YouTube video {VideoId} ({Title})", id.Value, title);
        return Results.Ok(new { Success = true });
    }

    private static IResult cacheVideo(
        [FromBody] CacheVideoRequest request,
        [FromServices] YouTubeDownloadQueue queue,
        [FromServices] ILogger<HomeSpeakerApi> logger)
    {
        using var activity = HomeSpeakerTelemetry.ActivitySource.StartActivity("CacheVideo");
        activity?.SetTag("video_title", request.Video?.Title);
        activity?.SetTag("video_id", request.Video?.Id);

        if (request.Video == null)
        {
            return Results.BadRequest("Video information is required");
        }

        if (VideoId.TryParse(request.Video.Id) is not { } id)
        {
            return invalidVideoId();
        }

        var result = queue.TryEnqueue([new YouTubeDownloadRequest(id.Value, request.Video.Title, request.Video.Author)]);
        if (result.Rejected)
        {
            return enqueueRefused(result);
        }

        logger.LogInformation("Queued YouTube video for caching: {Title} ({Id})", request.Video.Title, id.Value);
        return Results.Accepted(uri: null, new { Success = true, Message = "Video caching started", Title = request.Video.Title });
    }

    private static async Task<IResult> downloadYouTubeLink(
        [FromBody] YouTubeLinkRequest request,
        [FromServices] YoutubeService youtubeService,
        [FromServices] YouTubeDownloadQueue queue,
        [FromServices] ILogger<HomeSpeakerApi> logger,
        CancellationToken cancellationToken)
    {
        var link = YouTubeLink.TryParse(request.Url);
        if (link is null)
        {
            return Results.BadRequest("Not a YouTube video or playlist link");
        }

        if (!youtubeService.IsFfmpegAvailable())
        {
            return Results.Problem("ffmpeg is not available, so videos can't be converted to MP3", statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        YouTubeLinkContents contents;
        try
        {
            contents = await youtubeService.ResolveLinkAsync(link, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not read YouTube link {Url}", request.Url);
            return Results.Problem("Could not read that YouTube link.", statusCode: StatusCodes.Status502BadGateway);
        }

        var result = queue.TryEnqueue(YouTubeDownloads.RequestsFor(contents));
        if (result.Added == 0 && result.Rejected)
        {
            return enqueueRefused(result);
        }

        logger.LogInformation("Queued {Queued} of {Total} videos from {Url}", result.Added, contents.Videos.Count, request.Url);
        return Results.Accepted(uri: "/api/homespeaker/youtube/downloads", new { contents.PlaylistTitle, Total = contents.Videos.Count, Queued = result.Added, result.Error });
    }

    // Nothing queued: a full queue is a temporary condition (503), bad ids are the caller's mistake (400).
    private static IResult enqueueRefused(YouTubeEnqueueResult result) =>
        result.OverCapacity > 0
            ? Results.Problem(result.Error, statusCode: StatusCodes.Status503ServiceUnavailable)
            : Results.Problem(result.Error, statusCode: StatusCodes.Status400BadRequest);

    private static IResult getYouTubeDownloads([FromServices] YouTubeDownloadQueue queue) =>
        Results.Ok(queue.Snapshot().Select(d => new
        {
            d.VideoId,
            d.Title,
            d.Request.Collection,
            Status = d.Status.ToString(),
            d.Progress,
            d.Error,
        }));

    public record CacheVideoRequest(VideoDto Video);

    public record YouTubeLinkRequest(string Url);
}
