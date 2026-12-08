namespace HomeSpeaker.Server2.Services.ChurchMusic;

/// <summary>
/// One album or playlist in the Church's online music library (churchofjesuschrist.org/media/music). <see cref="Slug"/>
/// identifies it to the music API; <see cref="Section"/> is where it sits in the library ("Featured Collections ›
/// Tabernacle Choir Playlists"), empty for the hymnbooks at the top.
/// </summary>
public sealed record ChurchMusicCollection(string Slug, string Title, string Section, Uri? CoverUrl);
