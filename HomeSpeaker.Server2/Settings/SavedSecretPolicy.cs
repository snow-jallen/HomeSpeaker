using HomeSpeaker.Server2.Services.BleTemperature;
using HomeSpeaker.Server2.Services.Photos;

namespace HomeSpeaker.Server2.Settings;

/// <summary>
/// Keeps write-only secrets from following an address change. Secrets can't be read back from the settings page, but
/// without this anyone who can save settings could point the Immich URL (or Govee, the anchor feed, the temperature
/// hub) at their own server and have the workers send them the saved key. So when an address moves to another server
/// and its secret isn't typed again in the same save, the saved secret is cleared; a secret that comes from an
/// environment variable can't be cleared here, so the address change is refused instead.
/// </summary>
public static class SavedSecretPolicy
{
    public static IReadOnlyList<SecretUrlPair> Pairs { get; } =
    [
        new(SettingKeys.ImmichBaseUrl, SettingKeys.ImmichApiKey, "Immich URL", "Immich API key", AliasKey: ImmichOptionsFallback.ApiKeyConfigKey),
        new(SettingKeys.TemperatureApiBaseUrl, SettingKeys.TemperatureApiKey, "Govee API URL", "Govee API key", TrustedUrl: SettingKeys.GoveeApiBaseUrl),
        new(SettingKeys.AnchorsFeedUrl, SettingKeys.AnchorsFeedToken, "feed URL", "feed token"),
        new(SettingKeys.TemperatureHubUrl, HubToken.ConfigKey, "temperature hub URL", "temperature hub token"),
    ];

    /// <summary>
    /// The scheme, host and port of an http(s) URL, lower-cased, or null for anything else. Two URLs with the same
    /// origin reach the same server.
    /// </summary>
    public static string? Origin(string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? $"{uri.Scheme}://{uri.IdnHost}:{uri.Port}".ToLowerInvariant()
            : null;

    /// <summary>
    /// True when a typed URL is the saved one (scheme and host ignoring case, path ignoring a trailing slash), so a
    /// saved secret may be sent to it, e.g. by a "Load albums" or "Test" button. A typed URL can never collect the key.
    /// </summary>
    public static bool MaySendSavedSecret(string? typedUrl, string? savedUrl) =>
        normalize(typedUrl) is { } typed && normalize(savedUrl) is { } saved && string.Equals(typed, saved, StringComparison.Ordinal);

    /// <summary>Applies the rule to <paramref name="changes"/> (the database writes a save is about to make).</summary>
    public static SavedSecretOutcome Apply(
        IConfiguration configuration,
        IReadOnlyDictionary<string, string> dbValues,
        IReadOnlyDictionary<string, string?> changes)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(dbValues);
        ArgumentNullException.ThrowIfNull(changes);

        var result = new Dictionary<string, string?>(changes, StringComparer.OrdinalIgnoreCase);
        var notes = new List<string>();
        var errors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in Pairs)
        {
            if (!changes.TryGetValue(pair.UrlKey, out var newUrl))
            {
                continue;
            }

            // Clearing the address sends the secret nowhere; the trusted address is where the secret belongs anyway.
            var newOrigin = Origin(newUrl);
            if (newOrigin is null || newOrigin == Origin(configuration[pair.UrlKey]) || (pair.TrustedUrl is not null && newOrigin == Origin(pair.TrustedUrl)))
            {
                continue;
            }

            // Typed again in this save: the person saving knows it, so it may go to the new address.
            if (changes.TryGetValue(pair.SecretKey, out var typed) && !string.IsNullOrEmpty(typed))
            {
                continue;
            }

            var keys = pair.AliasKey is null ? new[] { pair.SecretKey } : [pair.SecretKey, pair.AliasKey];
            if (keys.Any(k => !string.IsNullOrWhiteSpace(valueOutsideDatabase(configuration, dbValues, k))))
            {
                result.Remove(pair.UrlKey);
                errors[pair.UrlKey] =
                    $"The {pair.SecretLabel} is set outside these settings (an environment variable) and would be sent to this new server. " +
                    $"Type the {pair.SecretLabel} here too, or change both where they are set.";
                continue;
            }

            var cleared = false;
            foreach (var key in keys.Where(k => dbValues.TryGetValue(k, out var saved) && !string.IsNullOrEmpty(saved)))
            {
                result[key] = null;
                cleared = true;
            }

            if (cleared)
            {
                notes.Add($"The saved {pair.SecretLabel} was cleared because the {pair.UrlLabel} now points at a different server; enter it again.");
            }
        }

        return new SavedSecretOutcome(result, notes, errors);
    }

    // The value a key would still have with no database settings: from environment variables, the command line or
    // appsettings.json.
    private static string? valueOutsideDatabase(IConfiguration configuration, IReadOnlyDictionary<string, string> dbValues, string key)
    {
        if (configuration is IConfigurationRoot root && root.Providers.Any(p => p is DatabaseSettingsConfigurationProvider))
        {
            foreach (var provider in root.Providers.Reverse())
            {
                if (provider is not DatabaseSettingsConfigurationProvider && provider.TryGet(key, out var value) && !string.IsNullOrWhiteSpace(value))
                {
                    return value;
                }
            }

            return null;
        }

        // No database provider to look past: whatever is set and isn't the saved value comes from elsewhere.
        var effective = configuration[key];
        return dbValues.TryGetValue(key, out var saved) && string.Equals(saved, effective, StringComparison.Ordinal) ? null : effective;
    }

    // Scheme and host are case-insensitive (Uri lowercases them); the path keeps its case, minus a trailing slash.
    private static string? normalize(string? url) =>
        Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? $"{uri.Scheme}://{uri.Authority}{uri.AbsolutePath.TrimEnd('/')}"
            : null;
}
