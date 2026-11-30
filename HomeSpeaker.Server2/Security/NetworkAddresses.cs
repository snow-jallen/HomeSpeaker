using System.Net;
using System.Net.Sockets;

namespace HomeSpeaker.Server2.Security;

/// <summary>Classifies IP addresses: which clients count as "the household" and which servers count as "the internet".</summary>
public static class NetworkAddresses
{
    /// <summary>
    /// True for addresses a household client can have: loopback, RFC 1918 (10/8, 172.16/12, 192.168/16), Tailscale's
    /// CGNAT range (100.64/10), link-local (169.254/16, fe80::/10) and IPv6 unique-local (fc00::/7, which includes
    /// Tailscale's fd7a:115c:a1e0::/48). IPv4-mapped IPv6 addresses are judged by their IPv4 address.
    /// </summary>
    public static bool IsLocalNetwork(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address))
        {
            return true;
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            Span<byte> b = stackalloc byte[4];
            address.TryWriteBytes(b, out _);
            return b[0] == 10
                || (b[0] == 172 && b[1] is >= 16 and <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 100 && b[1] is >= 64 and <= 127)
                || (b[0] == 169 && b[1] == 254);
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            Span<byte> b = stackalloc byte[16];
            address.TryWriteBytes(b, out _);
            return (b[0] & 0xFE) == 0xFC // fc00::/7 unique local
                || (b[0] == 0xFE && (b[1] & 0xC0) == 0x80); // fe80::/10 link-local
        }

        return false;
    }

    /// <summary>
    /// True only for globally routable unicast addresses: the kind of server an outgoing image fetch may reach. False for
    /// everything in <see cref="IsLocalNetwork"/> plus unspecified, "this network" (0/8), multicast, broadcast and
    /// reserved (240/4), IETF/benchmark/documentation ranges, IPv6 site-local, and any IPv6 form that embeds an IPv4
    /// address (mapped, compatible, NAT64, 6to4, Teredo) unless that IPv4 address is itself public.
    /// </summary>
    public static bool IsPublicUnicast(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IsLocalNetwork(address))
        {
            return false;
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            Span<byte> b = stackalloc byte[4];
            address.TryWriteBytes(b, out _);
            return !(b[0] == 0 // "this network"
                || b[0] >= 224 // multicast 224/4, reserved 240/4, broadcast
                || (b[0] == 192 && b[1] == 0 && b[2] is 0 or 2) // IETF protocol assignments, TEST-NET-1
                || (b[0] == 198 && b[1] is 18 or 19) // benchmarking
                || (b[0] == 198 && b[1] == 51 && b[2] == 100) // TEST-NET-2
                || (b[0] == 203 && b[1] == 0 && b[2] == 113)); // TEST-NET-3
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return false;
        }

        Span<byte> v6 = stackalloc byte[16];
        address.TryWriteBytes(v6, out _);
        if (address.Equals(IPAddress.IPv6None) || address.Equals(IPAddress.IPv6Any) || address.IsIPv6Multicast || address.IsIPv6SiteLocal)
        {
            return false;
        }

        // ::/96 (IPv4-compatible, deprecated): nothing legitimate lives there.
        if (v6[..12].IndexOfAnyExcept((byte)0) < 0)
        {
            return false;
        }

        // 64:ff9b::/96 NAT64: judge the embedded IPv4 address.
        if (v6[0] == 0x00 && v6[1] == 0x64 && v6[2] == 0xFF && v6[3] == 0x9B && v6[4..12].IndexOfAnyExcept((byte)0) < 0)
        {
            return IsPublicUnicast(new IPAddress(v6[12..]));
        }

        // 2002::/16 6to4: judge the embedded IPv4 address.
        if (v6[0] == 0x20 && v6[1] == 0x02)
        {
            return IsPublicUnicast(new IPAddress(v6[2..6]));
        }

        // 2001::/32 Teredo (the IPv4 address is obfuscated) and 2001:db8::/32 documentation.
        if (v6[0] == 0x20 && v6[1] == 0x01 && ((v6[2] == 0x00 && v6[3] == 0x00) || (v6[2] == 0x0D && v6[3] == 0xB8)))
        {
            return false;
        }

        // Global unicast is 2000::/3; everything else is reserved.
        return (v6[0] & 0xE0) == 0x20;
    }
}
