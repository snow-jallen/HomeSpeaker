using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace HomeSpeaker.Server2.Tests.Api;

/// <summary>
/// The iOS and watch apps call these routes, so a route that changes or disappears by accident must fail a test.
/// If you changed the API on purpose (additively, see HomeSpeakerMobile/Shared/APIClient.swift), update
/// <see cref="expected"/> from the "Actual" list in the failure message. Feature-module routes (temperature,
/// anchors, ...) are always mapped and answer 404 while their feature is off (see FeatureGate).
/// </summary>
public sealed class ApiRouteTableTests
{
    private static readonly string[] expected =
    [
        "DELETE /api/anchors/people/{personId}",
        "DELETE /api/bloodsugar/cache",
        "DELETE /api/forecast/cache",
        "DELETE /api/homespeaker/live-activities/{activityId}",
        "DELETE /api/homespeaker/player/sleep",
        "DELETE /api/homespeaker/playlists/{playlistName}",
        "DELETE /api/homespeaker/playlists/{playlistName}/songs",
        "DELETE /api/homespeaker/queue",
        "DELETE /api/homespeaker/radio/{streamId:int}",
        "DELETE /api/homespeaker/songs/{songId:int} [Admin]",
        "DELETE /api/push/devices/{installationId}",
        "DELETE /api/temperature/cache",
        "GET /api/anchors/board",
        "GET /api/anchors/people",
        "GET /api/anchors/people/{personId}/day",
        "GET /api/bloodsugar",
        "GET /api/diagnostics",
        "GET /api/features",
        "GET /api/forecast",
        "GET /api/homespeaker/media/match",
        "GET /api/homespeaker/offline/media",
        "GET /api/homespeaker/player/events",
        "GET /api/homespeaker/player/status",
        "GET /api/homespeaker/playlists",
        "GET /api/homespeaker/push/installations/{installationId}",
        "GET /api/homespeaker/queue",
        "GET /api/homespeaker/radio",
        "GET /api/homespeaker/songs",
        "GET /api/homespeaker/songs/{songId:int}/art",
        "GET /api/homespeaker/youtube/downloads",
        "GET /api/homespeaker/youtube/ffmpeg-status",
        "GET /api/homespeaker/youtube/search",
        "GET /api/music/recently-played",
        "GET /api/music/{songId:int}",
        "GET /api/photos/next",
        "GET /api/photos/{id}.jpg",
        "GET /api/photos/{id}/video",
        "GET /api/settings/ [Admin]",
        "GET /api/streams/image-search",
        "GET /api/temperature",
        "GET /api/temperature/capabilities",
        "GET /api/temperature/sensors",
        "POST /api/admin/lock",
        "POST /api/admin/unlock",
        "POST /api/anchors/anchors/{anchorId}/restore",
        "POST /api/anchors/anchors/{anchorId}/retire",
        "POST /api/anchors/people",
        "POST /api/anchors/people/{personId}/anchors",
        "POST /api/bloodsugar/refresh",
        "POST /api/forecast/refresh",
        "POST /api/homespeaker/folders/{folderPath}/enqueue",
        "POST /api/homespeaker/folders/{folderPath}/play",
        "POST /api/homespeaker/media/play",
        "POST /api/homespeaker/player/control",
        "POST /api/homespeaker/player/remove-from-playlist",
        "POST /api/homespeaker/player/sleep",
        "POST /api/homespeaker/playlists/{playlistName}/play",
        "POST /api/homespeaker/playlists/{playlistName}/songs",
        "POST /api/homespeaker/queue/shuffle",
        "POST /api/homespeaker/radio",
        "POST /api/homespeaker/radio/{streamId:int}/play",
        "POST /api/homespeaker/songs/enqueue-by-album",
        "POST /api/homespeaker/songs/enqueue-by-artist",
        "POST /api/homespeaker/songs/play-by-album",
        "POST /api/homespeaker/songs/play-by-artist",
        "POST /api/homespeaker/songs/{songId:int}/enqueue",
        "POST /api/homespeaker/songs/{songId:int}/play",
        "POST /api/homespeaker/stream/play",
        "POST /api/homespeaker/youtube/cache",
        "POST /api/homespeaker/youtube/download [Admin]",
        "POST /api/homespeaker/youtube/{videoId}/play",
        "POST /api/photos/sync",
        "POST /api/photos/{id}/hide",
        "POST /api/push/devices/register",
        "POST /api/settings/restart [Admin]",
        "POST /api/streams/upload-image",
        "POST /api/temperature/readings",
        "POST /api/temperature/refresh",
        "PUT /api/anchors/anchors/{anchorId}",
        "PUT /api/anchors/anchors/{anchorId}/days/{date}",
        "PUT /api/anchors/people/order",
        "PUT /api/anchors/people/{personId}",
        "PUT /api/anchors/people/{personId}/anchors/order",
        "PUT /api/homespeaker/albums/art",
        "PUT /api/homespeaker/live-activities/{activityId}",
        "PUT /api/homespeaker/player/repeat",
        "PUT /api/homespeaker/playlists/{oldName}/rename",
        "PUT /api/homespeaker/playlists/{playlistName}/reorder",
        "PUT /api/homespeaker/push/installations/{installationId}",
        "PUT /api/homespeaker/queue",
        "PUT /api/homespeaker/radio/{streamId:int}",
        "PUT /api/homespeaker/songs/{songId:int}",
        "PUT /api/settings/ [Admin]",
    ];

    [Fact]
    public void ApiRoutes_MatchTheApprovedList()
    {
        using var host = new ApiTestHost();

        var actual = ApiRoutes(host.App.Services);

        Assert.True(
            expected.SequenceEqual(actual, StringComparer.Ordinal),
            "The API route table changed. Actual:\n" + string.Join("\n", actual.Select(r => $"        \"{r}\",")));
    }

    /// <summary>"VERB /pattern", plus " [Admin]" when the route needs the admin policy, for every route under /api, sorted.</summary>
    internal static List<string> ApiRoutes(IServiceProvider services) =>
        services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/api/", StringComparison.Ordinal) == true)
            .SelectMany(e =>
            {
                var admin = e.Metadata.GetOrderedMetadata<IAuthorizeData>().Any(a => a.Policy == "Admin") ? " [Admin]" : "";
                var methods = e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["ANY"];
                return methods.Select(m => $"{m} {e.RoutePattern.RawText}{admin}");
            })
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();
}
