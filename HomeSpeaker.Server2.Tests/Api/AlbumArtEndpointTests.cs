using System.Net;
using System.Net.Http.Headers;
using HomeSpeaker.Server2.Services.AlbumArt;
using HomeSpeaker.Server2.Tests.AlbumArt;

namespace HomeSpeaker.Server2.Tests.Api;

public sealed class AlbumArtEndpointTests : IDisposable
{
    private static readonly byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52];
    private static readonly byte[] html = "<html><script>alert(document.cookie)</script></html>"u8.ToArray();

    private readonly ApiTestHost host = new();

    public void Dispose() => host.Dispose();

    [Fact]
    public async Task GetArt_HtmlInAPictureFrameClaimingTextHtml_IsNotServed()
    {
        var song = host.AddSong("evil.mp3", "Evil", picture: html, pictureMimeType: "text/html");
        using var client = host.CreateClient();

        var response = await client.GetAsync(new Uri($"/api/homespeaker/songs/{song.SongId}/art", UriKind.Relative));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.NotEqual("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.DoesNotContain("<script>", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetArt_ServesTheTypeOfTheBytes_NotTheTagsClaim_InASandbox()
    {
        var song = host.AddSong("png.mp3", "Png", picture: png, pictureMimeType: "text/html");
        using var client = host.CreateClient();

        var response = await client.GetAsync(new Uri($"/api/homespeaker/songs/{song.SongId}/art", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/png", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(png, await response.Content.ReadAsByteArrayAsync());
        Assert.Contains("sandbox", response.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.NotNull(response.Headers.ETag);
        Assert.Equal(TimeSpan.FromDays(1), response.Headers.CacheControl?.MaxAge);
    }

    [Fact]
    public async Task GetArt_WithTheCurrentETag_Returns304()
    {
        var song = host.AddSong("jpeg.mp3", "Jpeg", picture: TestMp3.Jpeg);
        using var client = host.CreateClient();
        var first = await client.GetAsync(new Uri($"/api/homespeaker/songs/{song.SongId}/art", UriKind.Relative));

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"/api/homespeaker/songs/{song.SongId}/art", UriKind.Relative));
        request.Headers.IfNoneMatch.Add(first.Headers.ETag!);
        var second = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotModified, second.StatusCode);
    }

    [Fact]
    public async Task GetArt_NoPicture_Is404WithAShortCache()
    {
        var song = host.AddSong("bare.mp3", "Bare");
        using var client = host.CreateClient();

        var response = await client.GetAsync(new Uri($"/api/homespeaker/songs/{song.SongId}/art", UriKind.Relative));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(TimeSpan.FromMinutes(5), response.Headers.CacheControl?.MaxAge);
    }

    [Fact]
    public async Task PutAlbumArt_HtmlBody_IsRejectedAndNothingIsWritten()
    {
        var song = host.AddSong("a.mp3", "A", album: "Record");
        using var client = host.CreateClient();

        var response = await client.PutAsync(new Uri("/api/homespeaker/albums/art?album=Record", UriKind.Relative), content(html, "image/jpeg"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(TestMp3.Pictures(song.Path!));
    }

    [Fact]
    public async Task PutAlbumArt_IgnoresTheClientContentType_AndStoresTheRealType()
    {
        var song = host.AddSong("a.mp3", "A", album: "Record");
        using var client = host.CreateClient();

        var response = await client.PutAsync(new Uri("/api/homespeaker/albums/art?album=Record", UriKind.Relative), content(png, "text/html"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var picture = Assert.Single(TestMp3.Pictures(song.Path!));
        Assert.Equal("image/png", picture.MimeType);
    }

    [Fact]
    public async Task PutAlbumArt_OverTheCap_IsRejected()
    {
        var song = host.AddSong("a.mp3", "A", album: "Record");
        var big = new byte[AlbumArtDownloader.MaxBytes + 1];
        TestMp3.Jpeg.CopyTo(big, 0);
        using var client = host.CreateClient();

        var response = await client.PutAsync(new Uri("/api/homespeaker/albums/art?album=Record", UriKind.Relative), content(big, "image/jpeg"));

        Assert.False(response.IsSuccessStatusCode);
        Assert.Empty(TestMp3.Pictures(song.Path!));
    }

    [Theory]
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }, "image/jpeg")]
    [InlineData(new byte[] { 0x47, 0x49, 0x46, 0x38, 0x39, 0x61 }, "image/gif")]
    [InlineData(new byte[] { 0x52, 0x49, 0x46, 0x46, 0, 0, 0, 0, 0x57, 0x45, 0x42, 0x50 }, "image/webp")]
    [InlineData(new byte[] { 0x3C, 0x73, 0x76, 0x67 }, null)] // "<svg"
    [InlineData(new byte[] { 0x52, 0x49, 0x46, 0x46, 0, 0, 0, 0, 0x57, 0x41, 0x56, 0x45 }, null)] // RIFF....WAVE
    public void ImageSignature_KnowsOnlyRasterImages(byte[] bytes, string? expected) =>
        Assert.Equal(expected, ImageSignature.DetectMimeType(bytes));

    private static ByteArrayContent content(byte[] bytes, string contentType)
    {
        var body = new ByteArrayContent(bytes);
        body.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        return body;
    }
}
