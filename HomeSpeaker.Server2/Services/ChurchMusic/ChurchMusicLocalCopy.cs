namespace HomeSpeaker.Server2.Services.ChurchMusic;

/// <summary>
/// What this speaker already has of one version of a collection: the song files in its folder and, if there is one,
/// how many songs its playlist holds.
/// </summary>
public sealed record ChurchMusicLocalCopy(string PlaylistName, IReadOnlySet<string> SavedFiles, int? PlaylistSongs)
{
    public bool Exists => SavedFiles.Count > 0 || PlaylistSongs is not null;

    /// <summary>Songs to show as "in your library": the playlist's count, else the files on disk.</summary>
    public int SongCount => PlaylistSongs ?? SavedFiles.Count;

    /// <summary>Reads the collection's folder and looks the playlist up by name (case-insensitively, as people type names).</summary>
    public static ChurchMusicLocalCopy Read(string mediaFolder, string collectionTitle, ChurchMusicVersion version, IReadOnlyDictionary<string, int> playlistSongCounts)
    {
        ArgumentNullException.ThrowIfNull(playlistSongCounts);
        var name = ChurchMusicNames.PlaylistName(collectionTitle, version);
        var folder = ChurchMusicNames.Folder(mediaFolder, name);
        var files = Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*.mp3").Select(Path.GetFileName).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return new ChurchMusicLocalCopy(name, files, playlistSongCounts.TryGetValue(name, out var count) ? count : null);
    }

    /// <summary>Tracks with a recording of <paramref name="version"/> that aren't saved here yet.</summary>
    public int NewSongs(IReadOnlyList<ChurchMusicTrack> tracks, ChurchMusicVersion version)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        return tracks.Count(t => ChurchMusicAudioPicker.Pick(t, version) is not null && !SavedFiles.Contains(ChurchMusicNames.FileName(t)));
    }

    public bool Has(ChurchMusicTrack track) => SavedFiles.Contains(ChurchMusicNames.FileName(track));
}
