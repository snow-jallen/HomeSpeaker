using HomeSpeaker.Server2.Settings;

namespace HomeSpeaker.Server2.Services.Photos;

/// <summary>
/// Decides whether "Load albums" may send the saved Immich key: only to the saved Immich address, so a typed URL
/// can never be used to collect the key. Any other address needs the key typed in. The same rule for every saved
/// secret is <see cref="SavedSecretPolicy.MaySendSavedSecret"/>.
/// </summary>
public static class ImmichSavedKeyPolicy
{
    public static bool Allows(string? typedUrl, string? savedUrl) => SavedSecretPolicy.MaySendSavedSecret(typedUrl, savedUrl);
}
