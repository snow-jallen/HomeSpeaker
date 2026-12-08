namespace HomeSpeaker.Server2.Services.ChurchMusic;

/// <summary>A collection in the <see cref="ChurchMusicDownloadQueue"/> and how far it has got.</summary>
public sealed class ChurchMusicDownload
{
    public ChurchMusicDownload(ChurchMusicCollection collection, ChurchMusicVersion version)
    {
        Collection = collection;
        Version = version;
        PlaylistName = ChurchMusicNames.PlaylistName(collection.Title, version);
    }

    public ChurchMusicCollection Collection { get; }

    public ChurchMusicVersion Version { get; }

    /// <summary>The playlist, album tag and folder name the songs go into.</summary>
    public string PlaylistName { get; }

    public ChurchMusicDownloadStatus Status { get; internal set; } = ChurchMusicDownloadStatus.Queued;

    /// <summary>Songs in the collection (known once its list is read).</summary>
    public int Total { get; internal set; }

    public int Saved { get; internal set; }

    public int AlreadyHad { get; internal set; }

    /// <summary>Songs with no recording of this version (sheet music only, or no accompaniment).</summary>
    public int Unavailable { get; internal set; }

    public int Failed { get; internal set; }

    /// <summary>The song being downloaded now.</summary>
    public string? Current { get; internal set; }

    /// <summary>The last thing that went wrong (a failed song, or the whole collection).</summary>
    public string? Error { get; internal set; }

    public int Processed => Saved + AlreadyHad + Unavailable + Failed;

    public double Progress => Total == 0 ? 0 : Math.Clamp((double)Processed / Total, 0, 1);

    public bool IsFinished => Status is not (ChurchMusicDownloadStatus.Queued or ChurchMusicDownloadStatus.Downloading);

    public bool Matches(string slug, ChurchMusicVersion version) =>
        Version == version && string.Equals(Collection.Slug, slug, StringComparison.Ordinal);
}
