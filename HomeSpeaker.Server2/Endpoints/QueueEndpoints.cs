using HomeSpeaker.Server2.Telemetry;
using Microsoft.AspNetCore.Mvc;

namespace HomeSpeaker.Server2.Endpoints;

/// <summary><c>/api/homespeaker/queue</c>: read, replace, shuffle and clear the speaker's play queue.</summary>
public static class QueueEndpoints
{
    internal static void Map(RouteGroupBuilder group)
    {
        // GET /api/homespeaker/queue
        group.MapGet("/queue", getPlayQueue)
            .WithName("GetPlayQueue")
            .WithSummary("Get current play queue")
            .WithDescription("Returns all songs currently in the playback queue");

        // PUT /api/homespeaker/queue
        group.MapPut("/queue", updateQueue)
            .WithName("UpdateQueue")
            .WithSummary("Update entire queue")
            .WithDescription("Replaces the current queue with the provided list of songs");

        // POST /api/homespeaker/queue/shuffle
        group.MapPost("/queue/shuffle", shuffleQueue)
            .WithName("ShuffleQueue")
            .WithSummary("Shuffle the queue")
            .WithDescription("Randomly reorders all songs in the current queue");

        // DELETE /api/homespeaker/queue
        group.MapDelete("/queue", clearQueue)
            .WithName("ClearQueue")
            .WithSummary("Clear the queue")
            .WithDescription("Removes all songs from the playback queue");
    }

    private static IResult getPlayQueue([FromServices] IMusicPlayer musicPlayer)
    {
        using var activity = HomeSpeakerTelemetry.ActivitySource.StartActivity("GetPlayQueue");

        var queue = musicPlayer.SongQueue.ToList();
        activity?.SetTag("queue_length", queue.Count);
        return Results.Ok(queue);
    }

    private static IResult updateQueue(
        [FromBody] UpdateQueueRequest request,
        [FromServices] IMusicPlayer musicPlayer,
        [FromServices] ILogger<HomeSpeakerApi> logger)
    {
        var songs = request.Songs?.ToList() ?? [];
        using var activity = HomeSpeakerTelemetry.ActivitySource.StartActivity("UpdateQueue");
        activity?.SetTag("song_count", songs.Count);

        musicPlayer.UpdateQueue(songs);
        logger.LogInformation("Replaced the queue with {Count} songs", songs.Count);
        return Results.Ok(new { Success = true, SongCount = songs.Count });
    }

    private static IResult shuffleQueue(
        [FromServices] IMusicPlayer musicPlayer,
        [FromServices] ILogger<HomeSpeakerApi> logger)
    {
        using var activity = HomeSpeakerTelemetry.ActivitySource.StartActivity("ShuffleQueue");

        musicPlayer.ShuffleQueue();
        logger.LogInformation("Shuffled the play queue");
        return Results.Ok(new { Success = true, Message = "Queue shuffled" });
    }

    private static IResult clearQueue(
        [FromServices] IMusicPlayer musicPlayer,
        [FromServices] ILogger<HomeSpeakerApi> logger)
    {
        using var activity = HomeSpeakerTelemetry.ActivitySource.StartActivity("ClearQueue");

        musicPlayer.ClearQueue();
        logger.LogInformation("Cleared the play queue");
        return Results.Ok(new { Success = true, Message = "Queue cleared" });
    }

    public record UpdateQueueRequest(IEnumerable<string> Songs);
}
