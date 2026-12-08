using HomeSpeaker.Server2.Services.AlbumArt;

namespace HomeSpeaker.Server2.Services.ChurchMusic;

/// <summary>One song to save: which recording, where, and the tags it gets (album = the playlist name).</summary>
public sealed record ChurchMusicSaveRequest(
    ChurchMusicTrack Track,
    ChurchMusicAudio Audio,
    string DestinationPath,
    string Album,
    int TrackNumber,
    AlbumArtImage? Cover);
