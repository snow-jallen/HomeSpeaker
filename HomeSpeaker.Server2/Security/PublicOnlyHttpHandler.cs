using System.Net;
using System.Net.Sockets;

namespace HomeSpeaker.Server2.Security;

/// <summary>
/// An HTTP handler for fetching images from URLs someone else supplied (station art, album covers): it only connects to
/// public internet addresses, so a URL can't be used to read the speaker's own loopback services, the router or anything
/// else on the LAN (SSRF). The check runs on the address actually connected to, after DNS, so a name that resolves (or
/// re-resolves) to a private address is refused too; redirects (at most <see cref="MaxRedirects"/>) go through the same
/// check. Never use it for radio streams: a household may stream from its own Icecast.
/// </summary>
public static class PublicOnlyHttpHandler
{
    public const int MaxRedirects = 3;

    /// <summary>A handler that refuses every non-public address (<see cref="NetworkAddresses.IsPublicUnicast"/>).</summary>
    public static SocketsHttpHandler Create() => Create(NetworkAddresses.IsPublicUnicast);

    /// <summary>A handler that connects only to addresses <paramref name="isAllowed"/> accepts (tests pass their own rule).</summary>
    public static SocketsHttpHandler Create(Func<IPAddress, bool> isAllowed)
    {
        ArgumentNullException.ThrowIfNull(isAllowed);
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = MaxRedirects,
            AutomaticDecompression = DecompressionMethods.All,
            // A proxy would be the address connected to, defeating the check.
            UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectCallback = (context, cancellationToken) => connectAsync(context.DnsEndPoint, isAllowed, cancellationToken),
        };
    }

    private static async ValueTask<Stream> connectAsync(DnsEndPoint endPoint, Func<IPAddress, bool> isAllowed, CancellationToken cancellationToken)
    {
        var host = endPoint.Host.Trim('[', ']');
        var addresses = IPAddress.TryParse(host, out var literal)
            ? [literal]
            : await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
        var allowed = addresses.Where(isAllowed).ToList();
        if (allowed.Count == 0)
        {
            throw new HttpRequestException($"Refusing to connect to {endPoint.Host}: it is not a public internet address.");
        }

        SocketException? lastError = null;
        foreach (var address in allowed)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, endPoint.Port), cancellationToken).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException ex)
            {
                socket.Dispose();
                lastError = ex;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        throw new HttpRequestException($"Couldn't connect to {endPoint.Host}.", lastError);
    }
}
