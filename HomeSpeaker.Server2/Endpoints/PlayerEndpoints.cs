using System.Diagnostics;
using System.Text.Json;
using HomeSpeaker.Server2.Services;
using HomeSpeaker.Server2.Telemetry;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using HttpJsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;

namespace HomeSpeaker.Server2.Endpoints;

/// <summary><c>/api/homespeaker/player/...</c> and <c>/stream/play</c>: status (polled or streamed), transport, volume, sleep timer and repeat.</summary>
public static class PlayerEndpoints
{
    public const int MinSleepMinutes = 1;
    public const int MaxSleepMinutes = 720;

    // The SSE stream re-sends the status at least this often, so clients see the elapsed time
    // move and can tell a quiet stream from a dead connection.
    private static readonly TimeSpan sseHeartbeatInterval = TimeSpan.FromSeconds(10);

    internal static void Map(RouteGroupBuilder group)
    {
        // POST /api/homespeaker/player/remove-from-playlist
        group.MapPost("/player/remove-from-playlist", removePlayingSongFromPlaylist)
            .WithName("RemovePlayingSongFromPlaylist")
            .WithSummary("Takes the playing song out of the playlist being played and skips it; 409 when no playlist is playing");

        // GET /api/homespeaker/player/status
        group.MapGet("/player/status", getPlayerStatus)
            .WithName("GetPlayerStatus")
            .WithSummary("Get current player status")
            .WithDescription("Returns current playback status including elapsed time, current song, and volume");

        // GET /api/homespeaker/player/events
        group.MapGet("/player/events", streamPlayerEvents)
            .WithName("StreamPlayerEvents")
            .WithSummary("Stream player status changes")
            .WithDescription("Server-Sent Events stream: a 'status' event with the player status on connect, on every material change, and every 10 seconds as a heartbeat")
            .Produces(StatusCodes.Status200OK, contentType: "text/event-stream");

        // POST /api/homespeaker/player/control
        group.MapPost("/player/control", playerControl)
            .WithName("PlayerControl")
            .WithSummary("Control player playback")
            .WithDescription("Control player operations like play, pause, stop, skip, and volume (0-100)");

        // POST /api/homespeaker/stream/play
        group.MapPost("/stream/play", playStream)
            .WithName("PlayStream")
            .WithSummary("Play a stream URL")
            .WithDescription("Starts playing audio from the specified stream URL");

        // POST /api/homespeaker/player/sleep
        group.MapPost("/player/sleep", setSleepTimer)
            .WithName("SetSleepTimer")
            .WithSummary("Set a sleep timer")
            .WithDescription("Schedules the player to stop after the specified number of minutes (1-720)");

        // DELETE /api/homespeaker/player/sleep
        group.MapDelete("/player/sleep", cancelSleepTimer)
            .WithName("CancelSleepTimer")
            .WithSummary("Cancel the sleep timer")
            .WithDescription("Cancels any active sleep timer");

        // PUT /api/homespeaker/player/repeat
        group.MapPut("/player/repeat", setRepeatMode)
            .WithName("SetRepeatMode")
            .WithSummary("Set repeat mode")
            .WithDescription("Enables or disables repeat mode for the player");
    }

    private static async Task<IResult> removePlayingSongFromPlaylist([FromServices] PlaylistService playlists) =>
        await playlists.RemovePlayingSongAsync() ? Results.NoContent() : Results.Conflict("No playlist is playing.");

    private static async Task<IResult> getPlayerStatus(
        [FromServices] IPlayerStatusProvider statusProvider,
        CancellationToken cancellationToken)
    {
        using var activity = HomeSpeakerTelemetry.ActivitySource.StartActivity("GetPlayerStatus");

        var playerStatus = await statusProvider.GetAsync(cancellationToken);
        activity?.SetTag("is_playing", playerStatus.StillPlaying);
        activity?.SetTag("current_song", playerStatus.CurrentSong?.Name ?? "none");
        return Results.Ok(playerStatus);
    }

    private static async Task streamPlayerEvents(
        HttpContext context,
        [FromServices] PlayerStatusBroadcaster broadcaster,
        [FromServices] IOptions<HttpJsonOptions> jsonOptions,
        [FromServices] ILogger<HomeSpeakerApi> logger)
    {
        var cancellationToken = context.RequestAborted;
        var serializerOptions = jsonOptions.Value.SerializerOptions;

        // text/event-stream isn't in the response compression MIME list, so UseResponseCompression
        // passes it through; disabling buffering makes every flush reach the client right away.
        context.Response.ContentType = "text/event-stream";
        context.Response.Headers.CacheControl = "no-cache";
        context.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

        // Subscribe before reading the initial status so no change can slip in between.
        using var subscription = broadcaster.Subscribe();
        logger.LogDebug("Player events stream opened");

        try
        {
            var current = await broadcaster.GetFreshAsync(PlayerStatusBroadcaster.RefreshInterval, cancellationToken);
            await writeStatusEventAsync(context.Response, current, serializerOptions, cancellationToken);

            while (!cancellationToken.IsCancellationRequested)
            {
                // A material change, or after the heartbeat interval the latest status (whose
                // elapsed time the broadcaster keeps fresh while this subscription exists).
                var update = await subscription.WaitForUpdateAsync(sseHeartbeatInterval, cancellationToken);

                // The broadcaster's first refresh after subscribing can repeat what was just sent.
                if (update is not null && !PlayerStatusChangeDetector.Compare(current, update).IsMaterial)
                {
                    continue;
                }

                current = update ?? await broadcaster.GetFreshAsync(PlayerStatusBroadcaster.RefreshInterval * 3, cancellationToken);
                await writeStatusEventAsync(context.Response, current, serializerOptions, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The client disconnected.
        }
        catch (IOException ex)
        {
            logger.LogDebug(ex, "Player events stream write failed; client likely disconnected");
        }

        logger.LogDebug("Player events stream closed");
    }

    private static async Task writeStatusEventAsync(
        HttpResponse response,
        PlayerStatusSnapshot snapshot,
        JsonSerializerOptions serializerOptions,
        CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(snapshot.Status, serializerOptions);
        await response.WriteAsync(ServerSentEventFormatter.Format("status", json), cancellationToken);
        await response.Body.FlushAsync(cancellationToken);
    }

    private static IResult playerControl(
        [FromBody] PlayerControlRequest request,
        [FromServices] IMusicPlayer musicPlayer,
        [FromServices] PlayerStateService playerStateService,
        [FromServices] ILogger<HomeSpeakerApi> logger)
    {
        using var activity = HomeSpeakerTelemetry.ActivitySource.StartActivity("PlayerControl");

        logger.LogInformation("Player control request: stop={Stop}, play={Play}, clearQueue={ClearQueue}, skipToNext={SkipToNext}, setVolume={SetVolume}, volumeLevel={VolumeLevel}",
            request.Stop, request.Play, request.ClearQueue, request.SkipToNext, request.SetVolume, request.VolumeLevel);

        if (request.Stop)
        {
            musicPlayer.Stop();
            activity?.AddEvent(new ActivityEvent("Player stopped"));
        }

        if (request.Play)
        {
            musicPlayer.ResumePlay();
            activity?.AddEvent(new ActivityEvent("Player resumed"));
        }

        if (request.ClearQueue)
        {
            musicPlayer.ClearQueue();
            activity?.AddEvent(new ActivityEvent("Queue cleared"));
        }

        if (request.SkipToNext)
        {
            musicPlayer.SkipToNext();
            activity?.AddEvent(new ActivityEvent("Skipped to next"));
        }

        if (request.SetVolume)
        {
            var volume = Math.Clamp(request.VolumeLevel, 0, 100);
            musicPlayer.SetVolume(volume);
            playerStateService.UpdateVolume(volume);
            activity?.SetTag("volume_level", volume);
        }

        return Results.Ok();
    }

    private static IResult playStream(
        [FromBody] PlayStreamRequest request,
        [FromServices] IMusicPlayer musicPlayer,
        [FromServices] ILogger<HomeSpeakerApi> logger)
    {
        using var activity = HomeSpeakerTelemetry.ActivitySource.StartActivity("PlayStream");
        activity?.SetTag("stream_url", request.StreamUrl);

        if (StreamUrl.Normalize(request.StreamUrl) is null)
        {
            return Results.BadRequest(new { Error = "StreamUrl must be an absolute http or https URL." });
        }

        musicPlayer.PlayStream(request.StreamUrl);
        logger.LogInformation("Playing stream: {StreamUrl}", request.StreamUrl);
        return Results.Ok(new { Success = true, StreamUrl = request.StreamUrl });
    }

    private static IResult setSleepTimer(
        [FromBody] SetSleepTimerRequest request,
        [FromServices] IMusicPlayer musicPlayer,
        [FromServices] ILogger<HomeSpeakerApi> logger)
    {
        if (request.Minutes is < MinSleepMinutes or > MaxSleepMinutes)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["minutes"] = [$"Minutes must be between {MinSleepMinutes} and {MaxSleepMinutes}."],
            });
        }

        musicPlayer.SetSleepTimer(request.Minutes);
        logger.LogInformation("Sleep timer set to {Minutes} minutes", request.Minutes);
        return Results.Ok(new { Success = true, Minutes = request.Minutes });
    }

    private static IResult cancelSleepTimer(
        [FromServices] IMusicPlayer musicPlayer,
        [FromServices] ILogger<HomeSpeakerApi> logger)
    {
        musicPlayer.CancelSleepTimer();
        logger.LogInformation("Sleep timer cancelled");
        return Results.Ok(new { Success = true });
    }

    private static IResult setRepeatMode(
        [FromBody] SetRepeatModeRequest request,
        [FromServices] IMusicPlayer musicPlayer,
        [FromServices] ILogger<HomeSpeakerApi> logger)
    {
        musicPlayer.RepeatMode = request.Enabled;
        logger.LogInformation("Repeat mode set to {Enabled}", request.Enabled);
        return Results.Ok(new { Success = true, RepeatMode = request.Enabled });
    }

    public record PlayerControlRequest(bool Stop, bool Play, bool ClearQueue, bool SkipToNext, bool SetVolume, int VolumeLevel);

    public record PlayStreamRequest(string StreamUrl);

    public record SetSleepTimerRequest(int Minutes);

    public record SetRepeatModeRequest(bool Enabled);
}
