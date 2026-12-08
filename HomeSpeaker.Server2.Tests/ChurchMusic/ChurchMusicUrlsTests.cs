using HomeSpeaker.Server2.Services.ChurchMusic;

namespace HomeSpeaker.Server2.Tests.ChurchMusic;

public sealed class ChurchMusicUrlsTests
{
    [Theory]
    [InlineData("https://assets.churchofjesuschrist.org/a/b.mp3", true)]
    [InlineData("https://www.churchofjesuschrist.org/imgs/x/full/400,/0/default", true)]
    [InlineData("https://churchofjesuschrist.org/x", true)]
    [InlineData("http://assets.churchofjesuschrist.org/a.mp3", false)]
    [InlineData("https://assets.churchofjesuschrist.org:8443/a.mp3", false)]
    [InlineData("https://churchofjesuschrist.org.evil.example/a.mp3", false)]
    [InlineData("https://notchurchofjesuschrist.org/a.mp3", false)]
    [InlineData("https://192.168.1.10/a.mp3", false)]
    [InlineData("file:///etc/passwd", false)]
    [InlineData("/relative/a.mp3", false)]
    [InlineData(null, false)]
    public void TryParse_AcceptsOnlyHttpsOnTheChurchSite(string? url, bool accepted) =>
        Assert.Equal(accepted, ChurchMusicUrls.TryParse(url) is not null);
}
