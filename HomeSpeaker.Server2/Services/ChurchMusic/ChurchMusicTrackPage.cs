namespace HomeSpeaker.Server2.Services.ChurchMusic;

/// <summary>One page of a collection's songs from the music API; <see cref="Total"/> counts every page.</summary>
public sealed record ChurchMusicTrackPage(IReadOnlyList<ChurchMusicTrack> Tracks, int Total);
