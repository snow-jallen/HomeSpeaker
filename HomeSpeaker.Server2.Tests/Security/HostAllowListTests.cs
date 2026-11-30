using HomeSpeaker.Server2.Security;

namespace HomeSpeaker.Server2.Tests.Security;

public sealed class HostAllowListTests
{
    private static HostAllowList create(string? configured = null) => new(["rpi42", "upstairs.example.org"], configured);

    [Theory]
    [InlineData("")]
    [InlineData("localhost")]
    [InlineData("LOCALHOST")]
    [InlineData("192.168.1.20")]
    [InlineData("100.101.102.103")]
    [InlineData("[::1]")]
    [InlineData("[fd7a:115c:a1e0::1]")]
    [InlineData("kitchen")]
    [InlineData("rpi42")]
    [InlineData("kitchen.local")]
    [InlineData("kitchen.local.")]
    [InlineData("kitchen.lan")]
    [InlineData("kitchen.home.arpa")]
    [InlineData("kitchen.tail1234.ts.net")]
    [InlineData("upstairs.example.org")]
    public void HouseholdNames_AreAllowed(string host)
    {
        Assert.True(create().IsAllowed(host));
    }

    [Theory]
    [InlineData("evil.example")]
    [InlineData("rebind.attacker.com")]
    [InlineData("kitchen.local.attacker.com")]
    [InlineData("ts.net.attacker.com")]
    [InlineData("[not-an-ip]")]
    [InlineData("example.org")]
    public void OtherNames_AreRefused(string host)
    {
        Assert.False(create().IsAllowed(host));
    }

    [Fact]
    public void ConfiguredNames_AndWildcards_AreAllowed()
    {
        var hosts = create("music.example.com; *.house.example.net");

        Assert.True(hosts.IsAllowed("music.example.com"));
        Assert.True(hosts.IsAllowed("kitchen.house.example.net"));
        Assert.False(hosts.IsAllowed("house.example.net.evil.com"));
        Assert.False(hosts.IsAllowed("other.example.com"));
    }

    [Fact]
    public void Star_AllowsEverything()
    {
        Assert.True(create("*").IsAllowed("anything.example"));
    }
}
