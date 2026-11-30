using HomeSpeaker.Server2.Settings;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;

namespace HomeSpeaker.Server2.Endpoints;

public static class AdminEndpoints
{
    public static IEndpointRouteBuilder MapAdminApi(this IEndpointRouteBuilder app)
    {
        // Antiforgery stays on for both posts: unlock validates via its [FromForm] binding, lock by binding the form
        // (the framework only enforces the token for handlers that bind form data). The Unlock page renders <AntiforgeryToken/>.
        app.MapPost("/api/admin/unlock", async (
            HttpContext context,
            IConfiguration configuration,
            PinAttemptLimiter limiter,
            TimeProvider timeProvider,
            [FromForm] string? pin,
            [FromForm] string? returnUrl) =>
        {
            var safeUrl = AdminPin.SafeReturnUrl(returnUrl);
            var encodedUrl = Uri.EscapeDataString(safeUrl);
            var clientKey = PinAttemptLimiter.ClientKey(context.Connection.RemoteIpAddress);
            var storedHash = configuration[AdminPin.ConfigKey];

            // The limiter takes this guess's slot before the hash runs, so parallel guesses all count.
            var result = await limiter.CheckAsync(
                clientKey,
                () => pin is not null && AdminPin.Verify(pin, storedHash),
                context.RequestAborted);
            switch (result)
            {
                case PinCheckResult.Locked:
                    return Results.Redirect($"/unlock?error=locked&returnUrl={encodedUrl}");
                case PinCheckResult.Wrong:
                    return Results.Redirect($"/unlock?error=1&returnUrl={encodedUrl}");
            }

            var principal = AdminSession.CreatePrincipal(storedHash, timeProvider.GetUtcNow());
            await context.SignInAsync(AdminPinHandler.SchemeName, principal, new AuthenticationProperties { IsPersistent = true });
            return Results.Redirect(safeUrl);
        });

        app.MapPost("/api/admin/lock", async (HttpContext context, [FromForm] IFormCollection form) =>
        {
            await context.SignOutAsync(AdminPinHandler.SchemeName);
            return Results.Redirect("/");
        });

        app.MapGet("/admin-check", () => Results.NoContent()).RequireAuthorization("Admin");

        return app;
    }
}
