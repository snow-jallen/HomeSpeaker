using HomeSpeaker.Server2.Models;

namespace HomeSpeaker.Server2.Components.Music.Library;

/// <summary>One line on the Recently Played page: a song, how many times in a row it played, and when it last did.</summary>
public sealed record RecentPlayRow(SongViewModel Song, int Times, DateTime? LastPlayedUtc);
