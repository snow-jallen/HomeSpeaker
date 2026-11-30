using HomeSpeaker.Server2.Data;
using HomeSpeaker.Shared;

namespace HomeSpeaker.Server2.Tests;

public class SongIdsTests
{
    [Fact]
    public void SamePath_SameIdWhateverElseIsInTheLibrary()
    {
        var before = songs("/music/b.mp3", "/music/c.mp3");
        SongIds.Assign(before, "/music");

        var after = songs("/music/a new album/1.mp3", "/music/c.mp3", "/music/b.mp3", "/music/aa.mp3");
        SongIds.Assign(after, "/music");

        Assert.Equal(id(before, "/music/b.mp3"), id(after, "/music/b.mp3"));
        Assert.Equal(id(before, "/music/c.mp3"), id(after, "/music/c.mp3"));
    }

    [Fact]
    public void Ids_AreNonNegativeAndUnique()
    {
        var library = Enumerable.Range(0, 5000).Select(i => new Song { Name = "s", Path = $"/music/Artist {i % 37}/Song {i}.mp3" }).ToList();

        SongIds.Assign(library, "/music");

        Assert.All(library, s => Assert.True(s.SongId >= 0));
        Assert.Equal(library.Count, library.Select(s => s.SongId).Distinct().Count());
    }

    [Fact]
    public void Collision_ResolvedByPathOrderWhateverTheInputOrder()
    {
        // Same relative path under two roots: one key, so a guaranteed collision.
        var first = songs("/elsewhere/x.mp3", "/music/x.mp3");
        var second = songs("/music/x.mp3", "/elsewhere/x.mp3");

        SongIds.Assign(first, "/music");
        SongIds.Assign(second, "/music");

        Assert.Equal(id(first, "/music/x.mp3"), id(second, "/music/x.mp3"));
        Assert.Equal(id(first, "/elsewhere/x.mp3"), id(second, "/elsewhere/x.mp3"));
        Assert.NotEqual(id(first, "/music/x.mp3"), id(first, "/elsewhere/x.mp3"));
    }

    [Theory]
    [InlineData("/music/Album/1.mp3", "/music", "Album/1.mp3")]
    [InlineData("/music/Album/1.mp3", "/music/", "Album/1.mp3")]
    [InlineData(@"C:\Music\Album\1.mp3", @"C:\Music", "Album/1.mp3")]
    [InlineData("/musicbox/1.mp3", "/music", "/musicbox/1.mp3")]
    [InlineData("/other/1.mp3", "/music", "/other/1.mp3")]
    public void KeyFor_IsRelativeToTheMediaFolder(string path, string root, string expected) =>
        Assert.Equal(expected, SongIds.KeyFor(path, root));

    [Fact]
    public void SameFileUnderADifferentMediaFolder_KeepsItsId()
    {
        var pi = songs("/music/Album/1.mp3");
        var dev = songs("/home/me/Music/Album/1.mp3");

        SongIds.Assign(pi, "/music");
        SongIds.Assign(dev, "/home/me/Music");

        Assert.Equal(pi[0].SongId, dev[0].SongId);
    }

    private static List<Song> songs(params string[] paths) => paths.Select(p => new Song { Name = Path.GetFileName(p), Path = p }).ToList();

    private static int id(List<Song> library, string path) => library.Single(s => s.Path == path).SongId;
}
