using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;

namespace HomeSpeaker.Server2.Settings;

/// <summary>
/// Re-checks the "Admin" policy from inside an interactive page. A Blazor circuit keeps the user it started with and
/// page authorization runs once, when the page opens, so a settings page opened before a PIN was set (or before it
/// changed) would otherwise keep saving. Call this at the top of every save, restart and PIN handler.
/// </summary>
public static class AdminGate
{
    public const string DeniedMessage = "Not saved: these settings are locked now (a PIN was set or changed). Reload the page and unlock with the PIN.";

    public static async Task<bool> IsAllowedAsync(AuthenticationStateProvider authenticationState, IAuthorizationService authorization)
    {
        ArgumentNullException.ThrowIfNull(authenticationState);
        ArgumentNullException.ThrowIfNull(authorization);
        var state = await authenticationState.GetAuthenticationStateAsync();
        return (await authorization.AuthorizeAsync(state.User, "Admin")).Succeeded;
    }
}
