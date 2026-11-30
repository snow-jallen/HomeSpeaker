using System.Text.Json.Serialization;

namespace HomeSpeaker.Shared;

public record Playlist(string Name, bool AlwaysShuffle, IEnumerable<Song> Songs)
{
    /// <summary>
    /// Set for playlists the server rebuilds automatically from play history ("most-loved", "rediscover");
    /// their songs are replaced on every refresh, so clients shouldn't offer to edit them. Null for hand-made playlists.
    /// </summary>
    [JsonPropertyName("autoKind")]
    public string? AutoKind { get; init; }
}
