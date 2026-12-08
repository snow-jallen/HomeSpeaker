using HomeSpeaker.Server2.Services.AlbumArt;

namespace HomeSpeaker.Server2.Services.ChurchMusic;

/// <summary>Fetches songs and covers from the Church's servers into the music folder.</summary>
public interface IChurchMusicTrackDownloader
{
    /// <summary>The collection's cover to embed, or null when there is none or it can't be read (songs are saved without art).</summary>
    Task<AlbumArtImage?> GetCoverAsync(Uri? url, CancellationToken cancellationToken);

    /// <summary>Downloads the song, converts it to MP3 if needed, tags it and moves it into place.</summary>
    Task SaveAsync(ChurchMusicSaveRequest request, CancellationToken cancellationToken);
}
