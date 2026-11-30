using HomeSpeaker.Server2.Data;
using HomeSpeaker.Server2.Services;
using HomeSpeaker.Server2.Telemetry;
using Microsoft.AspNetCore.Mvc;

namespace HomeSpeaker.Server2.Endpoints;

/// <summary>
/// <c>/api/homespeaker/radio/...</c>: saved internet radio stations. The iOS app creates, edits and deletes stations,
/// so every route stays open.
/// </summary>
public static class RadioEndpoints
{
    internal static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/radio", getRadioStreams)
            .WithName("GetRadioStreams")
            .WithSummary("Get all radio streams")
            .WithDescription("Returns all saved internet radio streams");

        group.MapPost("/radio/{streamId:int}/play", playRadioStream)
            .WithName("PlayRadioStream")
            .WithSummary("Play a radio stream")
            .WithDescription("Starts playing the specified internet radio stream");

        group.MapPost("/radio", createRadioStream)
            .WithName("CreateRadioStream")
            .WithSummary("Create a radio stream")
            .WithDescription("Adds a new internet radio stream to the library");

        group.MapPut("/radio/{streamId:int}", updateRadioStream)
            .WithName("UpdateRadioStream")
            .WithSummary("Update a radio stream")
            .WithDescription("Updates the name and URL of an existing radio stream, and optionally its art (FaviconFileName of an uploaded file, or FaviconUrl to download)");

        group.MapDelete("/radio/{streamId:int}", deleteRadioStream)
            .WithName("DeleteRadioStream")
            .WithSummary("Delete a radio stream")
            .WithDescription("Removes a radio stream from the library");
    }

    // Camel-case names spelled out: this is the RadioStream shape the iOS app decodes.
    private static object toDto(RadioStream s) => new
    {
        id = s.Id,
        name = s.Name,
        url = s.Url,
        faviconFileName = s.FaviconFileName,
        playCount = s.PlayCount,
        displayOrder = s.DisplayOrder,
    };

    private static async Task<IResult> getRadioStreams([FromServices] RadioStreamService radioStreamService)
    {
        var streams = await radioStreamService.GetAllStreamsAsync();
        return Results.Ok(streams.Select(toDto));
    }

    private static async Task<IResult> playRadioStream(
        [FromRoute] int streamId,
        [FromServices] RadioStreamService radioStreamService,
        [FromServices] IMusicPlayer musicPlayer,
        [FromServices] ILogger<HomeSpeakerApi> logger)
    {
        using var activity = HomeSpeakerTelemetry.ActivitySource.StartActivity("PlayRadioStream");
        activity?.SetTag("stream_id", streamId);

        var stream = await radioStreamService.GetStreamByIdAsync(streamId);
        if (stream == null)
        {
            return Results.NotFound($"Stream {streamId} not found");
        }

        await radioStreamService.IncrementPlayCountAsync(streamId);
        musicPlayer.PlayStream(stream.Url, stream.Name);
        logger.LogInformation("Playing radio stream {StreamId}: {Name}", streamId, stream.Name);
        return Results.Ok(new { Success = true, StreamId = streamId, Name = stream.Name });
    }

    private static async Task<IResult> createRadioStream(
        [FromBody] CreateRadioStreamRequest request,
        [FromServices] RadioStreamService radioStreamService,
        [FromServices] ILogger<HomeSpeakerApi> logger)
    {
        var requestError = RadioStreamRequestValidator.Validate(request.Name, request.Url)
            ?? validateFavicon(request.FaviconFileName, request.FaviconUrl, radioStreamService);
        if (requestError is not null)
        {
            return Results.BadRequest(requestError);
        }

        var stream = await radioStreamService.CreateStreamAsync(request.Name, request.Url, request.FaviconUrl, request.FaviconFileName);
        logger.LogInformation("Created radio stream {StreamId}: {Name}", stream.Id, stream.Name);
        return Results.Created($"/api/homespeaker/radio/{stream.Id}", new
        {
            Id = stream.Id,
            Name = stream.Name,
            Url = stream.Url,
            FaviconFileName = stream.FaviconFileName,
            PlayCount = stream.PlayCount,
            DisplayOrder = stream.DisplayOrder,
        });
    }

    private static async Task<IResult> updateRadioStream(
        [FromRoute] int streamId,
        [FromBody] UpdateRadioStreamRequest request,
        [FromServices] RadioStreamService radioStreamService,
        [FromServices] ILogger<HomeSpeakerApi> logger)
    {
        var requestError = RadioStreamRequestValidator.Validate(request.Name, request.Url)
            ?? validateFavicon(request.FaviconFileName, request.FaviconUrl, radioStreamService);
        if (requestError is not null)
        {
            return Results.BadRequest(requestError);
        }

        await radioStreamService.UpdateStreamAsync(streamId, request.Name, request.Url, request.FaviconUrl, request.FaviconFileName);
        var stream = await radioStreamService.GetStreamByIdAsync(streamId);
        if (stream == null)
        {
            return Results.NotFound();
        }

        logger.LogInformation("Updated radio stream {StreamId}: {Name}", streamId, stream.Name);
        return Results.Ok(new
        {
            Id = stream.Id,
            Name = stream.Name,
            Url = stream.Url,
            FaviconFileName = stream.FaviconFileName,
            PlayCount = stream.PlayCount,
            DisplayOrder = stream.DisplayOrder,
        });
    }

    private static string? validateFavicon(string? faviconFileName, string? faviconUrl, RadioStreamService radioStreamService) =>
        FaviconFileNameValidator.Validate(faviconFileName, radioStreamService.FaviconsDirectory)
            ?? FaviconFileNameValidator.ValidateDownloadUrl(faviconUrl);

    private static async Task<IResult> deleteRadioStream(
        [FromRoute] int streamId,
        [FromServices] RadioStreamService radioStreamService,
        [FromServices] ILogger<HomeSpeakerApi> logger)
    {
        await radioStreamService.DeleteStreamAsync(streamId);
        logger.LogInformation("Deleted radio stream {StreamId}", streamId);
        return Results.NoContent();
    }

    // Station art: FaviconFileName names a file already in the favicons folder (see POST /api/streams/upload-image)
    // and wins over FaviconUrl, an http(s) image to download. Omit both to leave the art unchanged.
    public record CreateRadioStreamRequest(string Name, string Url, string? FaviconFileName = null, string? FaviconUrl = null);

    public record UpdateRadioStreamRequest(string Name, string Url, string? FaviconFileName = null, string? FaviconUrl = null);
}
