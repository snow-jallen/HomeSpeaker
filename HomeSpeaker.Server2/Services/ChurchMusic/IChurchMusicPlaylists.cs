namespace HomeSpeaker.Server2.Services.ChurchMusic;

/// <summary>Keeps a downloaded collection's HomeSpeaker playlist up to date.</summary>
public interface IChurchMusicPlaylists
{
    /// <summary>
    /// Appends, in order, the songs not already on the playlist (made if it doesn't exist). Songs someone took off by
    /// hand come back only if the collection is downloaded again.
    /// </summary>
    Task AddMissingAsync(string playlistName, IReadOnlyList<string> songPaths, CancellationToken cancellationToken);
}
