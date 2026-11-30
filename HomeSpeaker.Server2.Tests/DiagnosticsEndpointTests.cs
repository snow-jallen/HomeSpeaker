using System.Net;
using System.Text.Json;
using HomeSpeaker.Server2.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace HomeSpeaker.Server2.Tests;

public class DiagnosticsEndpointTests
{
    [Fact]
    public async Task Diagnostics_NoPin_ReturnsLibraryAndLogs()
    {
        using var factory = new TestServerFactory();
        using var client = factory.CreateClient();

        // LifecycleEvents (removed with the other hosted services here) starts the first scan in the app.
        await factory.Services.GetRequiredService<Mp3Library>().StartLoading().WaitAsync(TimeSpan.FromSeconds(30));

        using var json = JsonDocument.Parse(await client.GetStringAsync(new Uri("/api/diagnostics", UriKind.Relative)));
        var root = json.RootElement;

        var syncs = root.GetProperty("library").GetProperty("recentSyncs");
        Assert.Equal("startup", syncs[0].GetProperty("reason").GetString());
        Assert.True(root.GetProperty("logs").TryGetProperty("byCategory", out _));
        Assert.Equal(JsonValueKind.Array, root.GetProperty("samples").ValueKind);
    }

    [Fact]
    public async Task Diagnostics_PinSetAndNotLocal_Forbidden()
    {
        using var factory = new TestServerFactory()
            .WithSettings(new Dictionary<string, string?> { [AdminPin.ConfigKey] = AdminPin.Hash("123456") });
        using var client = factory.CreateClient();

        var response = await client.GetAsync(new Uri("/api/diagnostics", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData("127.0.0.1", "localhost", null, 200)]
    [InlineData("::1", "[::1]", null, 200)]
    [InlineData("127.0.0.1", "127.0.0.1", null, 200)]
    [InlineData("127.0.0.1", "kitchen.local", null, 403)]
    [InlineData("127.0.0.1", "localhost", "X-Forwarded-For", 403)]
    [InlineData("127.0.0.1", "localhost", "Forwarded", 403)]
    [InlineData("127.0.0.1", "localhost", "X-Real-IP", 403)]
    [InlineData("192.168.1.20", "localhost", null, 403)]
    public async Task Diagnostics_PinSet_OpenOnlyToLocalhostWithoutProxyHeaders(string remote, string host, string? proxyHeader, int expected)
    {
        using var factory = new TestServerFactory()
            .WithSettings(new Dictionary<string, string?> { [AdminPin.ConfigKey] = AdminPin.Hash("123456") });
        _ = factory.Server;

        var context = await factory.Server.SendAsync(c =>
        {
            c.Request.Method = "GET";
            c.Request.Path = "/api/diagnostics";
            c.Request.Host = new Microsoft.AspNetCore.Http.HostString(host);
            c.Connection.RemoteIpAddress = System.Net.IPAddress.Parse(remote);
            if (proxyHeader is not null)
            {
                c.Request.Headers[proxyHeader] = "203.0.113.9";
            }
        });

        Assert.Equal(expected, context.Response.StatusCode);
    }
}
