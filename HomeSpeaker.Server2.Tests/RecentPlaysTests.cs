using System.Globalization;
using HomeSpeaker.Server2.Components.Music.Library;
using HomeSpeaker.Server2.Models;

namespace HomeSpeaker.Server2.Tests;

public sealed class RecentPlaysTests
{
    private static readonly DateTime now = new(2026, 11, 29, 20, 0, 0, DateTimeKind.Utc);

    private static SongViewModel song(string name) => new() { SongId = name.GetHashCode(StringComparison.Ordinal), Name = name, Artist = "A", Album = "B", Path = $"/m/{name}.mp3" };

    [Fact]
    public void Collapse_FoldsConsecutiveRepeatsAndKeepsNewestTime()
    {
        var a = song("a");
        var b = song("b");
        var rows = RecentPlays.Collapse(
        [
            (a, now.AddMinutes(-1)),
            (a, now.AddMinutes(-5)),
            (a, now.AddMinutes(-9)),
            (b, now.AddMinutes(-12)),
            (a, now.AddMinutes(-20)),
        ]);

        Assert.Equal(3, rows.Count);
        Assert.Equal(3, rows[0].Times);
        Assert.Equal(now.AddMinutes(-1), rows[0].LastPlayedUtc);
        Assert.Equal(1, rows[1].Times);
        Assert.Equal("a", rows[2].Song.Name);
    }

    [Fact]
    public void Collapse_HandlesMissingTimes()
    {
        var rows = RecentPlays.Collapse([(song("a"), null), (song("a"), null)]);

        var row = Assert.Single(rows);
        Assert.Equal(2, row.Times);
        Assert.Null(row.LastPlayedUtc);
    }

    [Theory]
    [InlineData(0.5, "just now")]
    [InlineData(5, "5 min ago")]
    [InlineData(150, "2 h ago")]
    [InlineData(60 * 30, "yesterday")]
    [InlineData(60 * 24 * 3.5, "3 days ago")]
    public void Ago_IsRelative(double minutesAgo, string expected)
    {
        Assert.Equal(expected, RecentPlays.Ago(now.AddMinutes(-minutesAgo), now, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Ago_OlderThanAWeekShowsTheDate()
    {
        Assert.Equal("1 Nov", RecentPlays.Ago(new DateTime(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc), now, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Ago_NullWhenUnknown()
    {
        Assert.Null(RecentPlays.Ago(null, now));
    }

    [Theory]
    [InlineData("Youtube Cache", "Youtube Cache", "Youtube Cache")]
    [InlineData("Artist", "Album", "Artist • Album")]
    [InlineData("", "Album", "Album")]
    [InlineData(null, null, "")]
    public void Subtitle_DropsRepeatedAlbum(string? artist, string? album, string expected)
    {
        Assert.Equal(expected, RecentPlays.Subtitle(artist, album));
    }
}
