namespace HomeSpeaker.Server2.Services.ChurchMusic;

/// <summary>The Church's online music library: its albums and playlists, and each one's songs.</summary>
public interface IChurchMusicCatalog
{
    Task<IReadOnlyList<ChurchMusicCollection>> GetCollectionsAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<ChurchMusicTrack>> GetTracksAsync(string slug, CancellationToken cancellationToken);
}
