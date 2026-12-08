using HomeSpeaker.Server2.Services.ChurchMusic;
using HomeSpeaker.Server2.Tests.Photos;

namespace HomeSpeaker.Server2.Tests.ChurchMusic;

public sealed class ChurchMusicLocalCopyTests : IDisposable
{
    private readonly TempDirectory media = new();

    public void Dispose() => media.Dispose();

    private static ChurchMusicTrack track(string slug, params string[] kinds) =>
        new(slug, slug, null, kinds.Select(k => new ChurchMusicAudio(k, new Uri($"https://assets.churchofjesuschrist.org/{slug}-{k}.mp3"), TimeSpan.Zero)).ToList());

    [Fact]
    public void Read_FindsTheFolderAndPlaylist_ForEachVersion()
    {
        var folder = ChurchMusicNames.Folder(media.Path, "Peaceful Moments");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "a.mp3"), []);
        File.WriteAllBytes(Path.Combine(folder, "notes.txt"), []);
        var playlists = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["peaceful moments"] = 5 };

        var sung = ChurchMusicLocalCopy.Read(media.Path, "Peaceful Moments", ChurchMusicVersion.Singing, playlists);
        var accompaniment = ChurchMusicLocalCopy.Read(media.Path, "Peaceful Moments", ChurchMusicVersion.Accompaniment, playlists);

        Assert.True(sung.Exists);
        Assert.Equal(5, sung.SongCount);
        Assert.Equal(["a.mp3"], sung.SavedFiles);
        Assert.False(accompaniment.Exists);
        Assert.Equal("Peaceful Moments (Accompaniment)", accompaniment.PlaylistName);
    }

    [Fact]
    public void NewSongs_CountsOnlyMissingTracksWithThatRecording()
    {
        var copy = new ChurchMusicLocalCopy("X", new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "have.mp3" }, 1);
        IReadOnlyList<ChurchMusicTrack> tracks =
        [
            track("have", "AUDIO_VOCAL"),
            track("new", "AUDIO_VOCAL"),
            track("accompaniment-only", "AUDIO_ACCOMPANIMENT"),
            track("sheet-music"),
        ];

        Assert.Equal(1, copy.NewSongs(tracks, ChurchMusicVersion.Singing));
        Assert.Equal(1, copy.NewSongs(tracks, ChurchMusicVersion.Accompaniment));
        Assert.True(copy.Has(tracks[0]));
    }
}
