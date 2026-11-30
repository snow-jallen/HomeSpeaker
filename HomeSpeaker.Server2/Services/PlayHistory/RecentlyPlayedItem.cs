namespace HomeSpeaker.Server2.Services.PlayHistory;

/// <summary>A song the speaker played, newest first in <see cref="RecentlyPlayedService"/>. The first five fields are the iOS app's <c>Song</c>.</summary>
public sealed record RecentlyPlayedItem(int SongId, string Name, string? Path, string? Album, string? Artist, DateTimeOffset PlayedAt);
