using System.Security.Cryptography;
using System.Text;

namespace HomeSpeaker.Server2.Services.BleTemperature;

/// <summary>
/// An optional shared secret between the Bluetooth hub and the speakers that send it readings. Set
/// <c>Temperature:HubToken</c> to the same value everywhere: the hub then takes readings only with a matching
/// <see cref="HeaderName"/> header, and senders add it. Unset, readings are accepted from anyone (as before).
/// </summary>
public static class HubToken
{
    public const string ConfigKey = "Temperature:HubToken";
    public const string HeaderName = "X-HomeSpeaker-Hub-Token";

    /// <summary>The configured token, or null when none is set.</summary>
    public static string? From(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return configuration[ConfigKey]?.Trim() is { Length: > 0 } token ? token : null;
    }

    /// <summary>True when no token is required, or <paramref name="presented"/> matches it (constant-time).</summary>
    public static bool Accepts(string? required, string? presented)
    {
        if (required is null)
        {
            return true;
        }

        if (presented is null)
        {
            return false;
        }

        var expected = SHA256.HashData(Encoding.UTF8.GetBytes(required));
        var actual = SHA256.HashData(Encoding.UTF8.GetBytes(presented.Trim()));
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }
}
