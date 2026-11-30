using Microsoft.AspNetCore.Authorization;

namespace HomeSpeaker.Server2.Settings;

/// <summary>
/// Satisfies the "Admin" policy when no PIN is set, or the user unlocked with the PIN that is set now (see
/// <see cref="AdminSession"/>). Checking the PIN here, not only when the cookie is read, also covers Blazor circuits,
/// which keep the user they started with: a page opened before the PIN changed stops passing.
/// </summary>
public sealed class AdminPinHandler(IConfiguration configuration, TimeProvider timeProvider) : AuthorizationHandler<AdminPinRequirement>
{
    public const string SchemeName = "HomeSpeakerAdmin";

    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, AdminPinRequirement requirement)
    {
        var storedHash = configuration[AdminPin.ConfigKey];
        if (string.IsNullOrWhiteSpace(storedHash) || AdminSession.IsCurrent(context.User, storedHash, timeProvider.GetUtcNow()))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}
