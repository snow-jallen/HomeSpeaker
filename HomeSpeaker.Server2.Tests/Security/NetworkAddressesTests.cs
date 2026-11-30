using System.Net;
using HomeSpeaker.Server2.Security;

namespace HomeSpeaker.Server2.Tests.Security;

public sealed class NetworkAddressesTests
{
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("10.1.2.3")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.255")]
    [InlineData("192.168.1.20")]
    [InlineData("100.64.0.1")]
    [InlineData("100.127.255.254")]
    [InlineData("169.254.10.10")]
    [InlineData("::1")]
    [InlineData("fd7a:115c:a1e0::1")]
    [InlineData("fc00::1")]
    [InlineData("fe80::1")]
    [InlineData("::ffff:192.168.1.20")]
    [InlineData("::ffff:127.0.0.1")]
    public void HouseholdAddresses_AreLocal(string address)
    {
        Assert.True(NetworkAddresses.IsLocalNetwork(IPAddress.Parse(address)));
        Assert.False(NetworkAddresses.IsPublicUnicast(IPAddress.Parse(address)));
    }

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("172.32.0.1")]
    [InlineData("100.128.0.1")]
    [InlineData("2606:4700:4700::1111")]
    [InlineData("::ffff:8.8.8.8")]
    public void InternetAddresses_AreNotLocal(string address)
    {
        Assert.False(NetworkAddresses.IsLocalNetwork(IPAddress.Parse(address)));
        Assert.True(NetworkAddresses.IsPublicUnicast(IPAddress.Parse(address)));
    }

    [Theory]
    [InlineData("0.0.0.0")]
    [InlineData("0.1.2.3")]
    [InlineData("224.0.0.1")]
    [InlineData("239.255.255.250")]
    [InlineData("255.255.255.255")]
    [InlineData("240.0.0.1")]
    [InlineData("198.18.0.1")]
    [InlineData("::")]
    [InlineData("ff02::1")]
    [InlineData("fec0::1")]
    [InlineData("::127.0.0.1")]
    [InlineData("64:ff9b::7f00:1")]
    [InlineData("64:ff9b::c0a8:0101")]
    [InlineData("2002:c0a8:0101::1")]
    [InlineData("2001:0:4136:e378::1")]
    [InlineData("2001:db8::1")]
    public void SpecialAddresses_AreNotPublic(string address)
    {
        Assert.False(NetworkAddresses.IsPublicUnicast(IPAddress.Parse(address)));
    }

    [Theory]
    [InlineData("64:ff9b::808:808")]
    [InlineData("2002:0808:0808::1")]
    public void EmbeddedPublicIpv4_IsPublic(string address)
    {
        Assert.True(NetworkAddresses.IsPublicUnicast(IPAddress.Parse(address)));
    }
}
