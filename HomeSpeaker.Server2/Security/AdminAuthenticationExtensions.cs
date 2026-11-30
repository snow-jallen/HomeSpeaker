using HomeSpeaker.Server2.Settings;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;

namespace HomeSpeaker.Server2.Security;

public static class AdminAuthenticationExtensions
{
    /// <summary>
    /// The admin PIN cookie, the "Admin" policy and the PIN guess limiter. The cookie lasts <see cref="AdminSession.SlidingLifetime"/>
    /// from the last visit, never more than <see cref="AdminSession.AbsoluteLifetime"/> from the unlock, and stops working when
    /// the PIN changes or is reset.
    /// </summary>
    public static IServiceCollection AddAdminAuthentication(this IServiceCollection services)
    {
        services.AddAuthentication()
            .AddCookie(AdminPinHandler.SchemeName, options =>
            {
                options.Cookie.Name = "hs-admin";
                options.Cookie.SameSite = SameSiteMode.Lax;
                // Secure over HTTPS; plain HTTP on the LAN still has to work.
                options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                options.Cookie.HttpOnly = true;
                options.ExpireTimeSpan = AdminSession.SlidingLifetime;
                options.SlidingExpiration = true;
                options.LoginPath = "/unlock";
                options.Events = new CookieAuthenticationEvents
                {
                    OnValidatePrincipal = validatePrincipalAsync,
                    OnRedirectToLogin = context => statusOrRedirect(context, StatusCodes.Status401Unauthorized),
                    OnRedirectToAccessDenied = context => statusOrRedirect(context, StatusCodes.Status403Forbidden),
                };
            });
        services.AddAuthorization(options =>
            options.AddPolicy("Admin", policy =>
            {
                policy.AddAuthenticationSchemes(AdminPinHandler.SchemeName);
                policy.AddRequirements(new AdminPinRequirement());
            }));
        services.AddCascadingAuthenticationState();
        services.AddSingleton<IAuthorizationHandler, AdminPinHandler>();
        services.AddSingleton(sp => new PinAttemptLimiter(sp.GetService<TimeProvider>() ?? TimeProvider.System));
        return services;
    }

    private static async Task validatePrincipalAsync(CookieValidatePrincipalContext context)
    {
        var services = context.HttpContext.RequestServices;
        var storedHash = services.GetRequiredService<IConfiguration>()[AdminPin.ConfigKey];
        var now = (services.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();
        if (!AdminSession.IsCurrent(context.Principal, storedHash, now))
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(AdminPinHandler.SchemeName);
        }
    }

    // Browsers going to an admin page are sent to /unlock; API callers get a status code they can act on.
    private static Task statusOrRedirect(RedirectContext<CookieAuthenticationOptions> context, int status)
    {
        if (context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = status;
            return Task.CompletedTask;
        }

        context.Response.Redirect(context.RedirectUri);
        return Task.CompletedTask;
    }
}
