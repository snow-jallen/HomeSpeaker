namespace HomeSpeaker.Server2.Data;

public class Playlist
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public bool AlwaysShuffle { get; set; }

    /// <summary>
    /// Set on playlists the server builds from play history (see <c>SmartPlaylistRules</c>);
    /// their songs are replaced on every refresh. Null for playlists people make.
    /// </summary>
    public string? AutoKind { get; set; }

    public List<PlaylistItem> Songs { get; set; } = new();
}
