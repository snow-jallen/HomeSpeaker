using System.Net;

namespace HomeSpeaker.Server2.Security;

/// <summary>
/// The Host header values HomeSpeaker answers to. This is the DNS-rebinding defence: a page on evil.example can make its
/// own name resolve to a speaker's LAN address, and the browser then treats the speaker as same-origin with the attack
/// page. The browser still sends <c>Host: evil.example</c>, so refusing names nobody on the LAN uses stops it. Allowed:
/// IP literals, localhost, single-label names (what a router's DNS hands out), names under suffixes no public DNS
/// answers for (.local, .lan, .home.arpa, .internal, .localdomain, .home), Tailscale's .ts.net, this machine's names,
/// and <c>Security:AllowedHosts</c> (semicolon-separated, <c>*.example.com</c> allowed).
/// </summary>
public sealed class HostAllowList
{
    public const string ConfigKey = "Security:AllowedHosts";

    private static readonly string[] privateSuffixes = [".local", ".lan", ".home.arpa", ".internal", ".localdomain", ".home", ".localhost", ".ts.net"];

    private readonly HashSet<string> exact = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> suffixes = [];
    private readonly bool allowAll;

    public HostAllowList(IEnumerable<string?> machineNames, string? configured)
    {
        ArgumentNullException.ThrowIfNull(machineNames);
        foreach (var name in machineNames)
        {
            if (normalize(name) is { Length: > 0 } host)
            {
                exact.Add(host);
            }
        }

        foreach (var entry in (configured ?? string.Empty).Split([';', ','], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (entry == "*")
            {
                allowAll = true;
            }
            else if (entry.StartsWith("*.", StringComparison.Ordinal))
            {
                suffixes.Add(normalize(entry[1..]));
            }
            else
            {
                exact.Add(normalize(entry));
            }
        }
    }

    /// <summary>Builds the list from configuration, <see cref="Environment.MachineName"/> and the host's mounted /etc/hostname.</summary>
    public static HostAllowList FromConfiguration(IConfiguration configuration, string hostHostnamePath)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        string? hostName = null;
        try
        {
            hostName = File.Exists(hostHostnamePath) ? File.ReadAllText(hostHostnamePath).Trim() : null;
        }
        catch (IOException)
        {
            // Unreadable: the machine name still counts.
        }
        catch (UnauthorizedAccessException)
        {
            // Same.
        }

        return new HostAllowList([Environment.MachineName, hostName], configuration[ConfigKey]);
    }

    /// <summary>True when HomeSpeaker should answer a request with this Host (without the port).</summary>
    public bool IsAllowed(string? host)
    {
        var name = normalize(host);

        // Browsers always send Host, so a request without one can't be a rebinding attack.
        if (allowAll || name.Length == 0)
        {
            return true;
        }

        if (name.StartsWith('[') && name.EndsWith(']'))
        {
            return IPAddress.TryParse(name[1..^1], out _);
        }

        if (IPAddress.TryParse(name, out _) || name == "localhost" || !name.Contains('.', StringComparison.Ordinal) || exact.Contains(name))
        {
            return true;
        }

        return privateSuffixes.Any(s => name.EndsWith(s, StringComparison.Ordinal))
            || suffixes.Any(s => name.EndsWith(s, StringComparison.Ordinal));
    }

    private static string normalize(string? host) => (host ?? string.Empty).Trim().TrimEnd('.').ToLowerInvariant();
}
