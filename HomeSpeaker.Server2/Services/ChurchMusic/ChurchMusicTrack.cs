namespace HomeSpeaker.Server2.Services.ChurchMusic;

/// <summary>
/// A song in a <see cref="ChurchMusicCollection"/>, in the collection's order. <see cref="Slug"/> is the API's unique id for
/// it and names the saved file, so the same song is never downloaded twice even when two share a title.
/// </summary>
public sealed record ChurchMusicTrack(string Slug, string Title, string? Artists, IReadOnlyList<ChurchMusicAudio> Audio);
