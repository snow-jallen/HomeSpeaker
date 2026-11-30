namespace HomeSpeaker.Server2;

/// <summary>
/// Gates endpoints on a feature flag per request: 404 while the flag is off, as if the route didn't exist. The flag
/// is read from <see cref="IConfiguration"/> on each request, so switching a feature on or off in settings applies to
/// the API at once, in step with <c>/api/features</c> and the UI.
/// </summary>
public static class FeatureGate
{
    public static TBuilder RequireFeature<TBuilder>(this TBuilder builder, Func<IConfiguration, bool> isEnabled)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(isEnabled);
        return builder.AddEndpointFilter(async (context, next) =>
            isEnabled(context.HttpContext.RequestServices.GetRequiredService<IConfiguration>())
                ? await next(context)
                : Results.NotFound());
    }
}
