using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;

namespace HomeSpeaker.Server2.Tests.Security;

/// <summary>The request guards in the running app: Host names (DNS rebinding), cross-site writes (CSRF) and client networks.</summary>
public sealed class RequestGuardTests
{
    private static readonly Uri featuresUri = new("/api/features", UriKind.Relative);

    // A body-less POST the household API takes without auth.
    private static readonly Uri shuffleUri = new("/api/homespeaker/queue/shuffle", UriKind.Relative);

    [Theory]
    [InlineData("localhost", HttpStatusCode.OK)]
    [InlineData("kitchen.local", HttpStatusCode.OK)]
    [InlineData("192.168.1.20:8080", HttpStatusCode.OK)]
    [InlineData("kitchen.tail1234.ts.net", HttpStatusCode.OK)]
    [InlineData("evil.example", HttpStatusCode.BadRequest)]
    public async Task Host_MustBeAHouseholdName(string host, HttpStatusCode expected)
    {
        using var factory = new TestServerFactory();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, featuresUri);
        request.Headers.Host = host;

        using var response = await client.SendAsync(request);

        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task Host_FromSecurityAllowedHosts_IsAccepted()
    {
        using var factory = new TestServerFactory().WithSettings(new Dictionary<string, string?> { ["Security:AllowedHosts"] = "*.example.com" });
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, featuresUri);
        request.Headers.Host = "music.example.com";

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("Sec-Fetch-Site", "cross-site")]
    [InlineData("Origin", "https://evil.example")]
    [InlineData("Origin", "http://localhost:9999")]
    [InlineData("Origin", "null")]
    public async Task CrossSiteWrite_IsForbidden(string header, string value)
    {
        using var factory = new TestServerFactory();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, shuffleUri);
        request.Headers.Add(header, value);

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("Origin", "http://localhost")]
    [InlineData("Sec-Fetch-Site", "same-origin")]
    [InlineData("Sec-Fetch-Site", "none")]
    public async Task SameOriginOrNativeWrite_IsNotRefusedByTheGuards(string? header, string? value)
    {
        using var factory = new TestServerFactory();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, shuffleUri);
        if (header is not null)
        {
            request.Headers.Add(header, value);
        }

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task CrossSiteRead_IsAllowed()
    {
        using var factory = new TestServerFactory();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, featuresUri);
        request.Headers.Add("Sec-Fetch-Site", "cross-site");
        request.Headers.Add("Origin", "https://evil.example");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task BlazorCircuit_FromAnotherSite_IsForbidden()
    {
        using var factory = new TestServerFactory();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/_blazor?id=abc", UriKind.Relative));
        request.Headers.Add("Origin", "https://evil.example");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData("8.8.8.8", false, StatusCodes.Status403Forbidden)]
    [InlineData("2606:4700:4700::1111", false, StatusCodes.Status403Forbidden)]
    [InlineData("8.8.8.8", true, StatusCodes.Status200OK)]
    [InlineData("192.168.1.20", false, StatusCodes.Status200OK)]
    [InlineData("100.100.1.2", false, StatusCodes.Status200OK)]
    [InlineData("::ffff:10.0.0.5", false, StatusCodes.Status200OK)]
    [InlineData("fd7a:115c:a1e0::5", false, StatusCodes.Status200OK)]
    public async Task Clients_OutsideTheHousehold_AreRefused(string address, bool allowPublic, int expected)
    {
        using var factory = new TestServerFactory().WithSettings(new Dictionary<string, string?>
        {
            ["Security:AllowPublicClients"] = allowPublic ? "true" : null,
        });
        _ = factory.Server;

        var context = await factory.Server.SendAsync(c =>
        {
            c.Request.Method = HttpMethods.Get;
            c.Request.Path = "/api/features";
            c.Connection.RemoteIpAddress = IPAddress.Parse(address);
        });

        Assert.Equal(expected, context.Response.StatusCode);
    }
}
