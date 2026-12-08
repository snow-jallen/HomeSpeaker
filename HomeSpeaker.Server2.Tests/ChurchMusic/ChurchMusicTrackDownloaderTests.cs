using System.Net;
using HomeSpeaker.Server2.Data;
using HomeSpeaker.Server2.Services.ChurchMusic;
using HomeSpeaker.Server2.Tests.AlbumArt;
using HomeSpeaker.Server2.Tests.Photos;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace HomeSpeaker.Server2.Tests.ChurchMusic;

public sealed class ChurchMusicTrackDownloaderTests : IDisposable
{
    private readonly TempDirectory media = new();
    private readonly Mp3Library library;

    public ChurchMusicTrackDownloaderTests()
    {
        library = new Mp3Library(new DefaultFileSource(media.Path), new DefaultTagParser(NullLogger<DefaultTagParser>.Instance), new OnDiskDataStore(), NullLogger<Mp3Library>.Instance);
    }

    public void Dispose()
    {
        library.Dispose();
        media.Dispose();
    }

    private ChurchMusicTrackDownloader create(FakeHttpMessageHandler handler) => new(
        new FakeHttpClientFactory(new HttpClient(handler)),
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [ConfigKeys.MediaFolder] = media.Path }).Build(),
        library,
        NullLogger<ChurchMusicTrackDownloader>.Instance);

    private static HttpResponseMessage bytes(byte[] body) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };

    private static ChurchMusicTrack track(string url) =>
        new("a-childs-prayer-2024", "A Child’s Prayer", "Brandon Pak, Emma Nissen", [new ChurchMusicAudio("AUDIO_VOCAL", new Uri(url), TimeSpan.FromSeconds(211))]);

    [Fact]
    public async Task Save_WritesATaggedMp3_WithTheCover()
    {
        var mp3 = TestMp3.SilentFrames();
        var downloader = create(new FakeHttpMessageHandler((request, _) => bytes(request.RequestUri!.Host.StartsWith("assets", StringComparison.Ordinal) ? mp3 : TestMp3.Jpeg)));
        var song = track("https://assets.churchofjesuschrist.org/v7/a_childs_prayer_2024.mp3");
        var destination = Path.Combine(ChurchMusicNames.Folder(media.Path, "Peaceful Moments"), ChurchMusicNames.FileName(song));

        var cover = await downloader.GetCoverAsync(new Uri("https://www.churchofjesuschrist.org/imgs/c/full/400,/0/default"), CancellationToken.None);
        await downloader.SaveAsync(new ChurchMusicSaveRequest(song, song.Audio[0], destination, "Peaceful Moments", 7, cover), CancellationToken.None);

        Assert.True(File.Exists(destination));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(destination)!, "*.part"));
        using var file = TagLib.File.Create(destination);
        Assert.Equal("A Child’s Prayer", file.Tag.Title);
        Assert.Equal(["Brandon Pak, Emma Nissen"], file.Tag.Performers);
        Assert.Equal("Peaceful Moments", file.Tag.Album);
        Assert.Equal(7u, file.Tag.Track);
        Assert.Equal(["Church Music"], file.Tag.Genres);
        Assert.Equal("image/jpeg", Assert.Single(file.Tag.Pictures).MimeType);
    }

    [Fact]
    public async Task Save_AudioOffTheChurchSite_IsRefused_WithoutARequest()
    {
        var handler = new FakeHttpMessageHandler((_, _) => bytes(TestMp3.SilentFrames()));
        var downloader = create(handler);
        // The parser already drops these; the downloader checks again in case a request is built some other way.
        var song = new ChurchMusicTrack("x", "X", null, [new ChurchMusicAudio("AUDIO_VOCAL", new Uri("https://example.com/x.mp3"), TimeSpan.Zero)]);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            downloader.SaveAsync(new ChurchMusicSaveRequest(song, song.Audio[0], Path.Combine(media.Path, "x.mp3"), "X", 1, null), CancellationToken.None));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Save_HttpError_LeavesNoFileBehind()
    {
        var downloader = create(new FakeHttpMessageHandler((_, _) => new HttpResponseMessage(HttpStatusCode.Forbidden)));
        var song = track("https://assets.churchofjesuschrist.org/v7/a.mp3");
        var destination = Path.Combine(media.Path, "Church Music", "X", "a.mp3");

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            downloader.SaveAsync(new ChurchMusicSaveRequest(song, song.Audio[0], destination, "X", 1, null), CancellationToken.None));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(destination)!));
    }

    [Fact]
    public async Task GetCover_NotAnImage_IsNull()
    {
        var downloader = create(new FakeHttpMessageHandler((_, _) => bytes("<html>"u8.ToArray())));

        Assert.Null(await downloader.GetCoverAsync(new Uri("https://www.churchofjesuschrist.org/imgs/c"), CancellationToken.None));
        Assert.Null(await downloader.GetCoverAsync(new Uri("https://example.com/c.jpg"), CancellationToken.None));
    }
}
