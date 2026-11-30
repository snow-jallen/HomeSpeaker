namespace HomeSpeaker.Server2.Endpoints;

/// <summary>
/// The <c>/api/homespeaker</c> REST API the iOS and watch apps use. Each route group lives in its own class;
/// routes, verbs and JSON field names are a contract with <c>HomeSpeakerMobile/Shared/APIClient.swift</c>
/// (guarded by <c>ApiRouteTableTests</c> and <c>ApiContractTests</c>), so change them only additively.
/// Unhandled exceptions become a generic problem response (<see cref="ApiErrorHandling"/>).
/// </summary>
public static class HomeSpeakerRestEndpoints
{
    public static RouteGroupBuilder MapHomeSpeakerApi(this WebApplication app)
    {
        var homeSpeakerGroup = app.MapGroup("/api/homespeaker")
            .WithTags("HomeSpeaker");

        SongEndpoints.Map(homeSpeakerGroup);
        AlbumArtEndpoints.Map(homeSpeakerGroup);
        PlayerEndpoints.Map(homeSpeakerGroup);
        FolderEndpoints.Map(homeSpeakerGroup);
        PlaylistEndpoints.Map(homeSpeakerGroup);
        QueueEndpoints.Map(homeSpeakerGroup);
        YouTubeEndpoints.Map(homeSpeakerGroup);
        RadioEndpoints.Map(homeSpeakerGroup);
        OfflineMediaEndpoints.Map(homeSpeakerGroup);
        LiveActivityEndpoints.Map(homeSpeakerGroup);

        return homeSpeakerGroup;
    }
}
