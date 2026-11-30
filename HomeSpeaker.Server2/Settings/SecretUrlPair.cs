namespace HomeSpeaker.Server2.Settings;

/// <summary>
/// A server address and the write-only secret HomeSpeaker sends to it. <paramref name="TrustedUrl"/> is an address the
/// secret may always go to (Govee's own API); <paramref name="AliasKey"/> is another key that can supply the secret.
/// </summary>
public sealed record SecretUrlPair(
    string UrlKey,
    string SecretKey,
    string UrlLabel,
    string SecretLabel,
    string? TrustedUrl = null,
    string? AliasKey = null);
