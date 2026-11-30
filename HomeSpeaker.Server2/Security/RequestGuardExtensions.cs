using HomeSpeaker.Server2.Services.BleTemperature;

namespace HomeSpeaker.Server2.Security;

public static class RequestGuardExtensions
{
    /// <summary>
    /// Refuses requests from outside the household's networks, with a Host the household doesn't use (DNS rebinding) or
    /// writing from another site's page (CSRF). Add it first, before static files and routing. See <see cref="RequestGuards"/>.
    /// </summary>
    public static IApplicationBuilder UseRequestGuards(this IApplicationBuilder app, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(app);
        var guards = RequestGuards.FromConfiguration(configuration, TemperatureSource.HostHostnamePath);
        return app.Use(async (context, next) =>
        {
            if (guards.Check(context) is { } status)
            {
                context.Response.StatusCode = status;
                return;
            }

            await next(context);
        });
    }
}
