using HomeSpeaker.Server2.Components.Music.Library;
using HomeSpeaker.Server2.Models;

namespace HomeSpeaker.Server2.Tests;

public sealed class LibraryGroupTests
{
    private static SongViewModel song(string name, string artist, string album = "") =>
        new() { Name = name, Artist = artist, Album = album, Path = $"/music/{name}.mp3" };

    [Fact]
    public void ByArtist_MergesSpellingsThatDifferOnlyInCaseSpacesOrPunctuation()
    {
        var groups = LibraryGroup.ByArtist(
        [
            song("a", "Inside Out"),
            song("b", "INSIDEOUT"),
            song("c", "inside-out"),
            song("d", "Inside Out"),
        ]);

        var group = Assert.Single(groups);
        Assert.Equal("Inside Out", group.Name);
        Assert.Equal(4, group.Songs.Count);
    }

    [Fact]
    public void ByArtist_TieGoesToMixedCase()
    {
        var groups = LibraryGroup.ByArtist([song("a", "ABBA"), song("b", "Abba")]);

        Assert.Equal("Abba", Assert.Single(groups).Name);
    }

    [Fact]
    public void ByArtist_SortsByNameAndPutsUnnamedLast()
    {
        var groups = LibraryGroup.ByArtist([song("a", ""), song("b", "zed"), song("c", "Alpha")]);

        Assert.Equal(["Alpha", "zed", ""], groups.Select(g => g.Name));
        Assert.True(groups[^1].IsUnnamed);
    }

    [Fact]
    public void ByAlbum_GroupsOnAlbum()
    {
        var groups = LibraryGroup.ByAlbum([song("a", "X", "One"), song("b", "X", "one"), song("c", "X", "Two")]);

        Assert.Equal(2, groups.Count);
        Assert.Equal(2, groups[0].Songs.Count);
    }

    [Theory]
    [InlineData("Inside Out", "insideout")]
    [InlineData("  AC/DC ", "acdc")]
    [InlineData("!!!", "!!!")]
    [InlineData(null, "")]
    public void KeyFor_KeepsLettersAndDigitsLowercased(string? name, string expected)
    {
        Assert.Equal(expected, LibraryGroup.KeyFor(name));
    }
}
