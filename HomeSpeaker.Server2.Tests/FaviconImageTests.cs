using System.Text;
using HomeSpeaker.Server2.Services;

namespace HomeSpeaker.Server2.Tests;

public sealed class FaviconImageTests
{
    [Theory]
    [InlineData("FFD8FFE000104A464946", ".jpg")]
    [InlineData("89504E470D0A1A0A0000", ".png")]
    [InlineData("474946383961", ".gif")]
    [InlineData("474946383761", ".gif")]
    [InlineData("524946460000000057454250565038", ".webp")]
    [InlineData("000001000100101000", ".ico")]
    public void RasterImages_AreRecognised(string hex, string extension)
    {
        Assert.Equal(extension, FaviconImage.DetectExtension(Convert.FromHexString(hex)));
    }

    [Theory]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\"></svg>")]
    [InlineData("<?xml version=\"1.0\"?><svg/>")]
    [InlineData("<html><body>router</body></html>")]
    [InlineData("{\"secret\":1}")]
    [InlineData("")]
    public void EverythingElse_IsRefused(string text)
    {
        Assert.Null(FaviconImage.DetectExtension(Encoding.UTF8.GetBytes(text)));
    }

    [Theory]
    [InlineData("89504E47")] // only half the PNG signature
    [InlineData("524946460000000041564920")] // RIFF but AVI, not WebP
    [InlineData("000001000000")] // icon header with no images
    [InlineData("000002000100")] // cursor, not icon
    public void LookAlikes_AreRefused(string hex)
    {
        Assert.Null(FaviconImage.DetectExtension(Convert.FromHexString(hex)));
    }
}
