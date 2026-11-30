using System.Net;
using System.Text;
using System.Text.Json;
using HomeSpeaker.Server2.Data;
using Microsoft.Extensions.DependencyInjection;

namespace HomeSpeaker.Server2.Tests.Api;

/// <summary>
/// The JSON the iOS and watch apps decode (HomeSpeakerMobile/Shared/Models.swift). Swift's Codable fails the whole
/// response when a non-optional property is missing, so every property the Swift model requires is asserted here.
/// </summary>
public sealed class ApiContractTests : IDisposable
{
    private static readonly string[] songFields = ["songId", "name", "path", "album", "artist"];

    private readonly ApiTestHost host = new();

    public void Dispose() => host.Dispose();

    [Fact]
    public async Task PlayerStatus_HasEveryFieldTheAppDecodes()
    {
        var song = host.AddSong("a.mp3", "Alpha", "Artist", "Album");
        host.Player.PlaySong(song);

        var root = await getJson("/api/homespeaker/player/status");

        // Swift PlayerStatus: stillPlaying, percentComplete and volume are required; the rest are optional but sent.
        assertHas(root, "elapsed", "remaining", "stillPlaying", "percentComplete", "currentSong", "volume",
            "sleepTimerActive", "sleepTimerRemainingMinutes", "repeatMode", "isStream", "streamName");
        Assert.Equal(JsonValueKind.True, root.GetProperty("stillPlaying").ValueKind);
        Assert.Equal(JsonValueKind.Number, root.GetProperty("percentComplete").ValueKind);
        Assert.Equal(JsonValueKind.Number, root.GetProperty("volume").ValueKind);
        Assert.Equal(JsonValueKind.String, root.GetProperty("elapsed").ValueKind);
        assertSong(root.GetProperty("currentSong"));
    }

    [Fact]
    public async Task Songs_AreSongObjects()
    {
        host.AddSong("a.mp3", "Alpha", "Artist", "Album");

        var root = await getJson("/api/homespeaker/songs");

        assertSong(Assert.Single(root.EnumerateArray()));
    }

    [Fact]
    public async Task Queue_IsSongObjects()
    {
        host.Player.EnqueueSong(host.AddSong("a.mp3", "Alpha", "Artist", "Album"));

        var root = await getJson("/api/homespeaker/queue");

        assertSong(Assert.Single(root.EnumerateArray()));
    }

    [Fact]
    public async Task Playlists_HaveNameShuffleAndSongs()
    {
        var song = host.AddSong("a.mp3", "Alpha", "Artist", "Album");
        using var client = host.CreateClient();
        var add = await client.PostAsync(
            new Uri("/api/homespeaker/playlists/Favorites/songs", UriKind.Relative),
            new StringContent(JsonSerializer.Serialize(new { songPath = song.Path }), Encoding.UTF8, "application/json"));
        add.EnsureSuccessStatusCode();

        var root = await getJson("/api/homespeaker/playlists");

        var playlist = Assert.Single(root.EnumerateArray());
        assertHas(playlist, "name", "alwaysShuffle", "songs");
        Assert.Equal("Favorites", playlist.GetProperty("name").GetString());
        assertSong(Assert.Single(playlist.GetProperty("songs").EnumerateArray()));
    }

    [Fact]
    public async Task RadioStreams_HaveEveryFieldTheAppDecodes()
    {
        using var client = host.CreateClient();
        var created = await client.PostAsync(
            new Uri("/api/homespeaker/radio", UriKind.Relative),
            new StringContent(JsonSerializer.Serialize(new { name = "Test FM", url = "https://example.com/stream" }), Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        // The create response is decoded as a RadioStream too.
        using var createdJson = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        assertStream(createdJson.RootElement);

        var root = await getJson("/api/homespeaker/radio");
        Assert.Contains(root.EnumerateArray(), s => s.GetProperty("name").GetString() == "Test FM");
        foreach (var stream in root.EnumerateArray())
        {
            assertStream(stream);
        }
    }

    [Fact]
    public async Task Features_HaveEveryFieldTheAppDecodes()
    {
        var root = await getJson("/api/features");

        assertHas(root, "temperatureEnabled", "bloodSugarEnabled", "forecastEnabled", "anchorsEnabled", "pushEnabled", "temperatureUnit", "photosEnabled");
        Assert.Equal(JsonValueKind.False, root.GetProperty("temperatureEnabled").ValueKind);
        Assert.Equal(JsonValueKind.False, root.GetProperty("bloodSugarEnabled").ValueKind);
    }

    [Fact]
    public async Task RecentlyPlayed_AreSongsWithWhenTheyPlayed()
    {
        var song = host.AddSong("a.mp3", "Alpha", "Artist", "Album");
        var playedAt = new DateTime(2026, 11, 20, 18, 30, 0, DateTimeKind.Utc);
        addPlay(song.Path!, playedAt);

        var root = await getJson("/api/music/recently-played?limit=20");

        var item = Assert.Single(root.EnumerateArray());
        assertSong(item);
        Assert.Equal(new DateTimeOffset(playedAt), item.GetProperty("playedAt").GetDateTimeOffset());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(100_000)]
    public async Task RecentlyPlayed_ClampsTheLimit(int limit)
    {
        var song = host.AddSong("a.mp3", "Alpha", "Artist", "Album");
        var start = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
        for (var i = 0; i < 205; i++)
        {
            addPlay(song.Path!, start.AddMinutes(i));
        }

        var root = await getJson($"/api/music/recently-played?limit={limit}");

        Assert.Equal(limit < 1 ? 1 : 200, root.GetArrayLength());
        Assert.Equal(new DateTimeOffset(start.AddMinutes(204)), root[0].GetProperty("playedAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task RecentlyPlayed_LeavesOutSongsNoLongerInTheLibrary()
    {
        host.AddSong("a.mp3", "Alpha", "Artist", "Album");
        addPlay("/gone/missing.mp3", DateTime.UtcNow);

        var root = await getJson("/api/music/recently-played");

        Assert.Equal(0, root.GetArrayLength());
    }

    private void addPlay(string path, DateTime timestamp)
    {
        using var scope = host.App.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MusicContext>();
        db.Impressions.Add(new Impression { SongPath = path, Timestamp = timestamp, PlayedBy = "test" });
        db.SaveChanges();
    }

    private async Task<JsonElement> getJson(string url)
    {
        using var client = host.CreateClient();
        var response = await client.GetAsync(new Uri(url, UriKind.Relative));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.Clone();
    }

    private static void assertSong(JsonElement song)
    {
        assertHas(song, songFields);
        Assert.Equal(JsonValueKind.Number, song.GetProperty("songId").ValueKind);
        Assert.Equal(JsonValueKind.String, song.GetProperty("name").ValueKind);
    }

    private static void assertStream(JsonElement stream)
    {
        assertHas(stream, "id", "name", "url", "faviconFileName", "playCount", "displayOrder");
        Assert.Equal(JsonValueKind.Number, stream.GetProperty("id").ValueKind);
        Assert.Equal(JsonValueKind.Number, stream.GetProperty("playCount").ValueKind);
        Assert.Equal(JsonValueKind.Number, stream.GetProperty("displayOrder").ValueKind);
    }

    private static void assertHas(JsonElement element, params string[] names)
    {
        foreach (var name in names)
        {
            Assert.True(element.TryGetProperty(name, out _), $"Missing \"{name}\" in {element}");
        }
    }
}
