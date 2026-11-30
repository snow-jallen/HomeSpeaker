using HomeSpeaker.Server2.Services;
using HomeSpeaker.Server2.Telemetry;
using Microsoft.AspNetCore.Mvc;

namespace HomeSpeaker.Server2.Endpoints;

/// <summary>
/// <c>/api/homespeaker/playlists/...</c>. The iOS app renames and deletes playlists, so those routes stay open
/// (playlists live in the database; no media file is touched).
/// </summary>
public static class PlaylistEndpoints
{
    internal static void Map(RouteGroupBuilder group)
    {
        // GET /api/homespeaker/playlists
        group.MapGet("/playlists", getPlaylists)
            .WithName("GetPlaylists")
            .WithSummary("Get all playlists")
            .WithDescription("Returns all playlists with their songs");

        // POST /api/homespeaker/playlists/{playlistName}/play
        group.MapPost("/playlists/{playlistName}/play", playPlaylist)
            .WithName("PlayPlaylist")
            .WithSummary("Play a playlist")
            .WithDescription("Starts playing all songs from the specified playlist");

        // PUT /api/homespeaker/playlists/{oldName}/rename
        group.MapPut("/playlists/{oldName}/rename", renamePlaylist)
            .WithName("RenamePlaylist")
            .WithSummary("Rename a playlist")
            .WithDescription("Changes the name of an existing playlist");

        // DELETE /api/homespeaker/playlists/{playlistName}
        group.MapDelete("/playlists/{playlistName}", deletePlaylist)
            .WithName("DeletePlaylist")
            .WithSummary("Delete a playlist")
            .WithDescription("Removes the specified playlist and all its contents");

        // POST /api/homespeaker/playlists/{playlistName}/songs
        group.MapPost("/playlists/{playlistName}/songs", addSongToPlaylist)
            .WithName("AddSongToPlaylist")
            .WithSummary("Add song to playlist")
            .WithDescription("Adds a song to the specified playlist");

        // DELETE /api/homespeaker/playlists/{playlistName}/songs
        group.MapDelete("/playlists/{playlistName}/songs", removeSongFromPlaylist)
            .WithName("RemoveSongFromPlaylist")
            .WithSummary("Remove song from playlist")
            .WithDescription("Removes a song from the specified playlist");

        // PUT /api/homespeaker/playlists/{playlistName}/reorder
        group.MapPut("/playlists/{playlistName}/reorder", reorderPlaylistSongs)
            .WithName("ReorderPlaylistSongs")
            .WithSummary("Reorder playlist songs")
            .WithDescription("Changes the order of songs in a playlist");
    }

    private static async Task<IResult> getPlaylists([FromServices] PlaylistService playlistService)
    {
        using var activity = HomeSpeakerTelemetry.ActivitySource.StartActivity("GetPlaylists");

        var playlists = (await playlistService.GetPlaylistsAsync()).ToList();
        activity?.SetTag("playlist_count", playlists.Count);
        return Results.Ok(playlists);
    }

    private static async Task<IResult> playPlaylist(
        [FromRoute] string playlistName,
        [FromServices] PlaylistService playlistService,
        [FromServices] ILogger<HomeSpeakerApi> logger)
    {
        using var activity = HomeSpeakerTelemetry.ActivitySource.StartActivity("PlayPlaylist");
        activity?.SetTag("playlist_name", playlistName);

        await playlistService.PlayPlaylistAsync(playlistName);
        logger.LogInformation("Playing playlist: {PlaylistName}", playlistName);
        return Results.Ok(new { Success = true, PlaylistName = playlistName });
    }

    private static async Task<IResult> renamePlaylist(
        [FromRoute] string oldName,
        [FromBody] RenamePlaylistRequest request,
        [FromServices] PlaylistService playlistService,
        [FromServices] ILogger<HomeSpeakerApi> logger)
    {
        using var activity = HomeSpeakerTelemetry.ActivitySource.StartActivity("RenamePlaylist");
        activity?.SetTag("old_name", oldName);
        activity?.SetTag("new_name", request.NewName);

        if (string.IsNullOrWhiteSpace(request.NewName))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["newName"] = ["The new name is required."],
            });
        }

        await playlistService.RenamePlaylistAsync(oldName, request.NewName);
        logger.LogInformation("Renamed playlist: {OldName} -> {NewName}", oldName, request.NewName);
        return Results.Ok(new { Success = true, OldName = oldName, NewName = request.NewName });
    }

    private static async Task<IResult> deletePlaylist(
        [FromRoute] string playlistName,
        [FromServices] PlaylistService playlistService,
        [FromServices] ILogger<HomeSpeakerApi> logger)
    {
        using var activity = HomeSpeakerTelemetry.ActivitySource.StartActivity("DeletePlaylist");
        activity?.SetTag("playlist_name", playlistName);

        await playlistService.DeletePlaylistAsync(playlistName);
        logger.LogInformation("Deleted playlist: {PlaylistName}", playlistName);
        return Results.Ok(new { Success = true, PlaylistName = playlistName });
    }

    private static async Task<IResult> addSongToPlaylist(
        [FromRoute] string playlistName,
        [FromBody] AddSongToPlaylistRequest request,
        [FromServices] PlaylistService playlistService,
        [FromServices] ILogger<HomeSpeakerApi> logger)
    {
        using var activity = HomeSpeakerTelemetry.ActivitySource.StartActivity("AddSongToPlaylist");
        activity?.SetTag("playlist_name", playlistName);
        activity?.SetTag("song_path", request.SongPath);

        await playlistService.AppendSongToPlaylistAsync(playlistName, request.SongPath);
        logger.LogInformation("Added song {SongPath} to playlist {PlaylistName}", request.SongPath, playlistName);
        return Results.Ok(new { Success = true, PlaylistName = playlistName, SongPath = request.SongPath });
    }

    private static async Task<IResult> removeSongFromPlaylist(
        [FromRoute] string playlistName,
        [FromBody] RemoveSongFromPlaylistRequest request,
        [FromServices] PlaylistService playlistService,
        [FromServices] ILogger<HomeSpeakerApi> logger)
    {
        using var activity = HomeSpeakerTelemetry.ActivitySource.StartActivity("RemoveSongFromPlaylist");
        activity?.SetTag("playlist_name", playlistName);
        activity?.SetTag("song_path", request.SongPath);

        await playlistService.RemoveSongFromPlaylistAsync(playlistName, request.SongPath);
        logger.LogInformation("Removed song {SongPath} from playlist {PlaylistName}", request.SongPath, playlistName);
        return Results.Ok(new { Success = true, PlaylistName = playlistName, SongPath = request.SongPath });
    }

    private static async Task<IResult> reorderPlaylistSongs(
        [FromRoute] string playlistName,
        [FromBody] ReorderPlaylistSongsRequest request,
        [FromServices] PlaylistService playlistService,
        [FromServices] ILogger<HomeSpeakerApi> logger)
    {
        var songPaths = request.SongPaths?.ToList() ?? [];
        using var activity = HomeSpeakerTelemetry.ActivitySource.StartActivity("ReorderPlaylistSongs");
        activity?.SetTag("playlist_name", playlistName);
        activity?.SetTag("song_count", songPaths.Count);

        await playlistService.ReorderPlaylistSongsAsync(playlistName, songPaths);
        logger.LogInformation("Reordered {Count} songs in playlist {PlaylistName}", songPaths.Count, playlistName);
        return Results.Ok(new { Success = true, PlaylistName = playlistName, SongCount = songPaths.Count });
    }

    public record RenamePlaylistRequest(string NewName);

    public record AddSongToPlaylistRequest(string SongPath);

    public record RemoveSongFromPlaylistRequest(string SongPath);

    public record ReorderPlaylistSongsRequest(IEnumerable<string> SongPaths);
}
