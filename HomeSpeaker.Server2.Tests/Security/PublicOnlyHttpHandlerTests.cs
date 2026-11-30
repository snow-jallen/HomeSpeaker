using System.Net;
using System.Net.Sockets;
using System.Text;
using HomeSpeaker.Server2.Security;

namespace HomeSpeaker.Server2.Tests.Security;

public sealed class PublicOnlyHttpHandlerTests
{
    [Theory]
    [InlineData("http://127.0.0.1:1/logo.png")]
    [InlineData("http://localhost:1/logo.png")]
    [InlineData("http://192.168.1.1/")]
    [InlineData("http://[::1]:1/")]
    [InlineData("http://169.254.169.254/latest/meta-data/")]
    public async Task PrivateAddresses_AreNeverConnectedTo(string url)
    {
        using var client = new HttpClient(PublicOnlyHttpHandler.Create());

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(new Uri(url)));

        Assert.Contains("not a public internet address", ex.Message + ex.InnerException?.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AllowedAddress_IsFetched()
    {
        using var server = new TinyServer(_ => "HTTP/1.1 200 OK\r\nContent-Type: image/png\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok");
        using var client = new HttpClient(PublicOnlyHttpHandler.Create(a => a.Equals(IPAddress.Loopback)));

        var body = await client.GetStringAsync(new Uri($"http://127.0.0.1:{server.Port}/logo.png"));

        Assert.Equal("ok", body);
    }

    [Fact]
    public async Task ARedirectToARefusedAddress_IsRefused()
    {
        // Only 127.0.0.1 is "public" here; the redirect goes to 127.0.0.2, another loopback address.
        using var server = new TinyServer(port => $"HTTP/1.1 302 Found\r\nLocation: http://127.0.0.2:{port}/secret\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
        using var client = new HttpClient(PublicOnlyHttpHandler.Create(a => a.Equals(IPAddress.Loopback)));

        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(new Uri($"http://127.0.0.1:{server.Port}/logo.png")));
        Assert.Equal(1, server.Requests);
    }

    [Fact]
    public void Proxies_AreNotUsed()
    {
        using var handler = PublicOnlyHttpHandler.Create();

        Assert.False(handler.UseProxy);
        Assert.Equal(PublicOnlyHttpHandler.MaxRedirects, handler.MaxAutomaticRedirections);
    }

    /// <summary>Answers every connection on 127.0.0.1 with a canned HTTP response.</summary>
    private sealed class TinyServer : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource stop = new();
        private int requests;

        public TinyServer(Func<int, string> response)
        {
            listener.Start();
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            _ = Task.Run(async () =>
            {
                while (!stop.IsCancellationRequested)
                {
                    try
                    {
                        using var socket = await listener.AcceptSocketAsync(stop.Token);
                        Interlocked.Increment(ref requests);
                        var buffer = new byte[4096];
                        await socket.ReceiveAsync(buffer, SocketFlags.None, stop.Token);
                        await socket.SendAsync(Encoding.ASCII.GetBytes(response(Port)), SocketFlags.None, stop.Token);
                        socket.Shutdown(SocketShutdown.Both);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                    catch (SocketException)
                    {
                        // Next connection.
                    }
                }
            });
        }

        public int Port { get; }

        public int Requests => Volatile.Read(ref requests);

        public void Dispose()
        {
            stop.Cancel();
            listener.Stop();
            stop.Dispose();
        }
    }
}
