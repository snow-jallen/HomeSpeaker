namespace HomeSpeaker.Server2.Services.ChurchMusic;

/// <summary>Where a downloaded collection lives: its playlist name, folder and file names.</summary>
public static class ChurchMusicNames
{
    public const string RootFolder = "Church Music";

    /// <summary>The HomeSpeaker playlist (and album tag) for a collection: its title, marked when it's the accompaniment.</summary>
    public static string PlaylistName(string collectionTitle, ChurchMusicVersion version) =>
        version == ChurchMusicVersion.Accompaniment ? $"{collectionTitle.Trim()} (Accompaniment)" : collectionTitle.Trim();

    /// <summary>{media}/Church Music/{playlist name}.</summary>
    public static string Folder(string mediaFolder, string playlistName) =>
        Path.Combine(mediaFolder, RootFolder, SafeFileName.From(playlistName));

    /// <summary>The track's API slug, which is unique and stable, so a second download of a collection only fetches what's new.</summary>
    public static string FileName(ChurchMusicTrack track)
    {
        ArgumentNullException.ThrowIfNull(track);
        return SafeFileName.From(track.Slug) + ".mp3";
    }
}
