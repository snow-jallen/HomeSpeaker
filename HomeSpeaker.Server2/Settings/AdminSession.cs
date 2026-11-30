using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;

namespace HomeSpeaker.Server2.Settings;

/// <summary>
/// What the admin cookie carries and when it still counts: it names the PIN it was unlocked with (a fingerprint of the
/// stored hash, so changing or resetting the PIN ends every session) and when it was issued (sessions slide for
/// <see cref="SlidingLifetime"/> but never outlive <see cref="AbsoluteLifetime"/>).
/// </summary>
public static class AdminSession
{
    public const string PinClaim = "hs:pin";
    public const string IssuedClaim = "hs:issued";

    public static readonly TimeSpan SlidingLifetime = TimeSpan.FromDays(7);
    public static readonly TimeSpan AbsoluteLifetime = TimeSpan.FromDays(30);

    private static readonly TimeSpan clockSkew = TimeSpan.FromMinutes(5);

    /// <summary>A short digest of the stored PIN hash, or null when no PIN is set.</summary>
    public static string? Fingerprint(string? storedHash)
    {
        if (string.IsNullOrWhiteSpace(storedHash))
        {
            return null;
        }

        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(storedHash.Trim()));
        return Convert.ToBase64String(digest, 0, 16);
    }

    public static ClaimsPrincipal CreatePrincipal(string? storedHash, DateTimeOffset now)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.Name, "admin"),
            new(IssuedClaim, now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)),
        };
        if (Fingerprint(storedHash) is { } fingerprint)
        {
            claims.Add(new Claim(PinClaim, fingerprint));
        }

        return new ClaimsPrincipal(new ClaimsIdentity(claims, AdminPinHandler.SchemeName));
    }

    /// <summary>True when <paramref name="user"/> unlocked with the PIN that is set now, within the absolute lifetime.</summary>
    public static bool IsCurrent(ClaimsPrincipal? user, string? storedHash, DateTimeOffset now)
    {
        var identity = user?.Identities.FirstOrDefault(i =>
            i.IsAuthenticated && string.Equals(i.AuthenticationType, AdminPinHandler.SchemeName, StringComparison.Ordinal));
        if (identity is null)
        {
            return false;
        }

        var expected = Fingerprint(storedHash);
        var actual = identity.FindFirst(PinClaim)?.Value;
        if (expected is null || actual is null ||
            !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(actual)))
        {
            return false;
        }

        if (!long.TryParse(identity.FindFirst(IssuedClaim)?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds))
        {
            return false;
        }

        DateTimeOffset issued;
        try
        {
            issued = DateTimeOffset.FromUnixTimeSeconds(seconds);
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }

        return issued <= now + clockSkew && now - issued <= AbsoluteLifetime;
    }
}
