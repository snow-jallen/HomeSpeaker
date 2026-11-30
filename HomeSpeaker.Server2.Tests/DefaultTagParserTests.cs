using HomeSpeaker.Server2.Tests.AlbumArt;
using HomeSpeaker.Server2.Tests.Photos;
using Microsoft.Extensions.Logging.Abstractions;

namespace HomeSpeaker.Server2.Tests;

public sealed class DefaultTagParserTests : IDisposable
{
    private readonly TempDirectory folder = new();
    private readonly DefaultTagParser parser = new(NullLogger<DefaultTagParser>.Instance);

    public void Dispose() => folder.Dispose();

    [Fact]
    public void CreateSong_ReadsTitleArtistAndAlbum()
    {
        var path = TestMp3.Create(folder.Path, "track.mp3", "Clair de Lune", "Debussy", "Suite bergamasque");

        var song = parser.CreateSong(path);

        Assert.Equal("Clair de Lune", song.Name);
        Assert.Equal("Debussy", song.Artist);
        Assert.Equal("Suite bergamasque", song.Album);
        Assert.Equal(path, song.Path);
    }

    [Fact]
    public void CreateSong_NoTitle_UsesTheFileName()
    {
        var path = TestMp3.Create(folder.Path, "Some Song.MP3", "", null, null);

        var song = parser.CreateSong(path);

        Assert.Equal("Some Song", song.Name);
        Assert.Equal(DefaultTagParser.UnknownArtist, song.Artist);
        Assert.Null(song.Album);
    }

    [Theory]
    [InlineData("/music/a.mp3", "a")]
    [InlineData("/music/LOUD.MP3", "LOUD")]
    [InlineData("/music/mixed.Mp3", "mixed")]
    [InlineData("/music/my.mp3.song.mp3", "my.mp3.song")]
    [InlineData("/music/no-extension", "no-extension")]
    public void TitleFromFileName_StripsMp3InAnyCase(string path, string expected) =>
        Assert.Equal(expected, DefaultTagParser.TitleFromFileName(path));

    [Fact]
    public void UpdateSongTags_WritesTagsThatReadBack()
    {
        var path = TestMp3.Create(folder.Path, "track.mp3", "Old", "Old Artist", "Old Album");

        parser.UpdateSongTags(path, "New", "New Artist", "New Album");
        var song = parser.CreateSong(path);

        Assert.Equal("New", song.Name);
        Assert.Equal("New Artist", song.Artist);
        Assert.Equal("New Album", song.Album);
    }

    [Fact]
    public void CreateSong_NotAnMp3_Throws()
    {
        var path = Path.Combine(folder.Path, "junk.mp3");
        File.WriteAllText(path, "this is not audio");

        Assert.ThrowsAny<Exception>(() => parser.CreateSong(path));
    }
}
