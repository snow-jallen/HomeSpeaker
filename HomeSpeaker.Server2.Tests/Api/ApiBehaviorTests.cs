using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using HomeSpeaker.Server2.Services;
using HomeSpeaker.Server2.Settings;
using HomeSpeaker.Shared;
using Microsoft.Extensions.DependencyInjection;

namespace HomeSpeaker.Server2.Tests.Api;

/// <summary>Admin gating, input validation, the error contract and caching headers of the REST API.</summary>
public sealed class ApiBehaviorTests
{
    private static Dictionary<string, string?> withPin() => new() { [AdminPin.ConfigKey] = AdminPin.Hash("123456") };

    private static StringContent json(object body) => new(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

    [Fact]
    public async Task DeleteSong_RemovesTheSongFromTheLibrary()
    {
        using var host = new ApiTestHost();
        var song = host.AddSong("doomed.mp3", "Doomed");
        using var client = host.CreateClient();

        var response = await client.DeleteAsync(new Uri($"/api/homespeaker/songs/{song.SongId}", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(File.Exists(song.Path));
        Assert.True(File.Exists(Path.Combine(host.DeletedFolder, "doomed.mp3")));
        Assert.DoesNotContain(host.App.Services.GetRequiredService<Mp3Library>().Songs, s => s.Path == song.Path);
    }

    [Fact]
    public async Task DeleteSong_Unknown_Is404()
    {
        using var host = new ApiTestHost();
        using var client = host.CreateClient();

        var response = await client.DeleteAsync(new Uri("/api/homespeaker/songs/987654", UriKind.Relative));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task DeleteSong_WithAPinAndNoAdminCookie_DoesNothing()
    {
        using var host = new ApiTestHost(withPin());
        var song = host.AddSong("kept.mp3", "Kept");
        using var client = host.CreateClient();

        var response = await client.DeleteAsync(new Uri($"/api/homespeaker/songs/{song.SongId}", UriKind.Relative));

        Assert.False(response.IsSuccessStatusCode);
        Assert.True(File.Exists(song.Path));
    }

    [Fact]
    public async Task YouTubeDownload_WithAPinAndNoAdminCookie_IsRefused()
    {
        using var host = new ApiTestHost(withPin());
        using var client = host.CreateClient();

        var response = await client.PostAsync(
            new Uri("/api/homespeaker/youtube/download", UriKind.Relative),
            json(new { url = "https://www.youtube.com/watch?v=dQw4w9WgXcQ" }));

        Assert.False(response.IsSuccessStatusCode);
    }

    [Fact]
    public async Task AppRoutes_StayOpen_WithAPin()
    {
        // What the iOS app calls must keep working on a speaker with an admin PIN (the app can't unlock).
        using var host = new ApiTestHost(withPin());
        var song = host.AddSong("a.mp3", "A", album: "Record");
        using var client = host.CreateClient();

        var update = await client.PutAsync(new Uri($"/api/homespeaker/songs/{song.SongId}", UriKind.Relative), json(new { name = "B", artist = "C", album = "Record" }));
        var art = new ByteArrayContent([0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10]);
        art.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        var putArt = await client.PutAsync(new Uri("/api/homespeaker/albums/art?album=Record", UriKind.Relative), art);

        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        Assert.Equal(HttpStatusCode.OK, putArt.StatusCode);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(721)]
    [InlineData(-1)]
    public async Task SleepTimer_OutOfRange_Is400(int minutes)
    {
        using var host = new ApiTestHost();
        using var client = host.CreateClient();

        var response = await client.PostAsync(new Uri("/api/homespeaker/player/sleep", UriKind.Relative), json(new { minutes }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("too-short")]
    [InlineData("waytoolongforavideoid")]
    public async Task YouTubePlay_InvalidVideoId_Is400(string videoId)
    {
        using var host = new ApiTestHost();
        using var client = host.CreateClient();

        var response = await client.PostAsync(new Uri($"/api/homespeaker/youtube/{videoId}/play", UriKind.Relative), content: null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(host.Player.Streams);
    }

    [Fact]
    public async Task YouTubeCache_InvalidVideoId_Is400()
    {
        using var host = new ApiTestHost();
        using var client = host.CreateClient();

        var response = await client.PostAsync(
            new Uri("/api/homespeaker/youtube/cache", UriKind.Relative),
            json(new { video = new { title = "T", id = "../../etc", url = "u", thumbnail = (string?)null, author = (string?)null, duration = (string?)null } }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task BacklightToggle_IsGone()
    {
        using var host = new ApiTestHost();
        using var client = host.CreateClient();

        var response = await client.PostAsync(new Uri("/api/homespeaker/backlight/toggle", UriKind.Relative), content: null);

        Assert.False(response.IsSuccessStatusCode);
    }

    [Fact]
    public async Task UnhandledException_IsAGenericProblem_WithoutTheExceptionText()
    {
        using var host = new ApiTestHost(configureServices: s => s.AddSingleton<IPlayerStatusProvider, ThrowingStatusProvider>());
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        var response = await client.GetAsync(new Uri("/api/homespeaker/player/status", UriKind.Relative));

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(ThrowingStatusProvider.Secret, body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MalformedBody_Is400_Not500()
    {
        using var host = new ApiTestHost();
        using var client = host.CreateClient();

        var response = await client.PostAsync(
            new Uri("/api/homespeaker/player/sleep", UriKind.Relative),
            new StringContent("{not json", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task MusicStream_HasValidators_AndAnswers304()
    {
        using var host = new ApiTestHost();
        var song = host.AddSong("a.mp3", "A");
        using var client = host.CreateClient();

        var first = await client.GetAsync(new Uri($"/api/music/{song.SongId}", UriKind.Relative));
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"/api/music/{song.SongId}", UriKind.Relative));
        request.Headers.IfNoneMatch.Add(first.Headers.ETag!);
        var second = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal("audio/mpeg", first.Content.Headers.ContentType?.MediaType);
        Assert.NotNull(first.Content.Headers.LastModified);
        Assert.Equal("bytes", first.Headers.AcceptRanges.Single());
        Assert.Equal(HttpStatusCode.NotModified, second.StatusCode);
    }

    [Fact]
    public async Task MusicStream_Range_IsPartial()
    {
        using var host = new ApiTestHost();
        var song = host.AddSong("a.mp3", "A");
        using var client = host.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"/api/music/{song.SongId}", UriKind.Relative));
        request.Headers.Range = new RangeHeaderValue(0, 99);

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
        Assert.Equal(100, (await response.Content.ReadAsByteArrayAsync()).Length);
    }

    [Fact]
    public async Task OfflineMedia_HasValidators_AndAnswers304()
    {
        using var host = new ApiTestHost();
        var song = host.AddSong("a.mp3", "A");
        using var client = host.CreateClient();
        var url = new Uri($"/api/homespeaker/offline/media?songPath={Uri.EscapeDataString(song.Path!)}", UriKind.Relative);

        var first = await client.GetAsync(url);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.IfNoneMatch.Add(first.Headers.ETag!);
        var second = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.NotModified, second.StatusCode);
    }

    [Fact]
    public async Task UploadImage_HtmlClaimingToBePng_IsRejected()
    {
        using var host = new ApiTestHost();
        using var client = host.CreateClient();
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent("<html><script>alert(1)</script></html>"u8.ToArray());
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "evil.png");

        var response = await client.PostAsync(new Uri("/api/streams/upload-image", UriKind.Relative), form);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task OpenApiDocument_IsServedInDevelopment()
    {
        using var host = new ApiTestHost(environment: "Development");
        using var client = host.CreateClient();

        var response = await client.GetAsync(new Uri("/openapi/v1.json", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("/api/homespeaker/player/status", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    private sealed class ThrowingStatusProvider : IPlayerStatusProvider
    {
        public const string Secret = "connection string with password=hunter2";

        public Task<PlayerStatusDto> GetAsync(CancellationToken cancellationToken) => throw new InvalidOperationException(Secret);
    }
}
