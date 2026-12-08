using System.Text.Json;
using HomeSpeaker.Server2.Services.ChurchMusic;
using HomeSpeaker.Server2.Tests.Photos;
using Microsoft.Extensions.Caching.Memory;

namespace HomeSpeaker.Server2.Tests.ChurchMusic;

public sealed class ChurchMusicClientTests : IDisposable
{
    private readonly MemoryCache cache = new(new MemoryCacheOptions());

    public void Dispose() => cache.Dispose();

    private static string songs(int from, int count, int total) => JsonSerializer.Serialize(new
    {
        data = Enumerable.Range(from, count).Select(i => new { title = $"Song {i}", slug = $"song-{i}", assets = Array.Empty<object>() }),
        total,
    });

    private static Dictionary<string, string> query(Uri uri) =>
        uri.Query.TrimStart('?').Split('&').Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));

    [Fact]
    public async Task GetTracks_PagesUntilTotal_AndAsksInCollectionOrder()
    {
        var handler = new FakeHttpMessageHandler((request, _) =>
        {
            var identifier = JsonDocument.Parse(query(request.RequestUri!)["identifier"]).RootElement;
            var offset = identifier.GetProperty("offset").GetInt32();
            return FakeHttpMessageHandler.Json(offset == 0 ? songs(0, ChurchMusicClient.PageSize, 600) : songs(offset, 100, 600));
        });
        var client = new ChurchMusicClient(new FakeHttpClientFactory(new HttpClient(handler) { BaseAddress = ChurchMusicUrls.Site }), cache);

        var tracks = await client.GetTracksAsync("hymns", CancellationToken.None);

        Assert.Equal(600, tracks.Count);
        Assert.Equal(2, handler.Requests.Count);
        var first = handler.Requests[0].Request.RequestUri!;
        Assert.Equal("/media/music/api", first.AbsolutePath);
        Assert.Equal("songsFilteredList", query(first)["type"]);
        var identifier = JsonDocument.Parse(query(first)["identifier"]).RootElement;
        Assert.Equal("hymns", identifier.GetProperty("bookQueryList")[0].GetString());
        Assert.Equal("bookSongPosition", identifier.GetProperty("orderByKey")[0].GetString());
    }

    [Fact]
    public async Task GetTracks_ShortPage_Stops_AndIsCached()
    {
        // The API sometimes counts songs it doesn't list (60 counted, 48 returned).
        var handler = new FakeHttpMessageHandler((_, _) => FakeHttpMessageHandler.Json(songs(0, 48, 60)));
        var client = new ChurchMusicClient(new FakeHttpClientFactory(new HttpClient(handler) { BaseAddress = ChurchMusicUrls.Site }), cache);

        var tracks = await client.GetTracksAsync("tabernacle-choir-music", CancellationToken.None);
        var again = await client.GetTracksAsync("tabernacle-choir-music", CancellationToken.None);

        Assert.Equal(48, tracks.Count);
        Assert.Same(tracks, again);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task GetCollections_ReadsTheLandingPage()
    {
        var handler = new FakeHttpMessageHandler((_, _) => new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent("""<script>window.renderData={"data":{"libraryData":{"entries":[{"$model":"musicLibraryItem","slug":"hymns","title":"Hymns"}]}}}</script>"""),
        });
        var client = new ChurchMusicClient(new FakeHttpClientFactory(new HttpClient(handler) { BaseAddress = ChurchMusicUrls.Site }), cache);

        var collections = await client.GetCollectionsAsync(CancellationToken.None);

        Assert.Equal("hymns", Assert.Single(collections).Slug);
        Assert.Equal("https://www.churchofjesuschrist.org/media/music?lang=eng", handler.Requests[0].Request.RequestUri!.AbsoluteUri);
    }
}
