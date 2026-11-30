using HomeSpeaker.Server2.Endpoints;

namespace HomeSpeaker.Server2;

public static class FeatureModules
{
    /// <summary>
    /// Maps the endpoints of each optional feature module. They are always mapped and gated per request
    /// (<see cref="FeatureGate"/>): 404 while the feature's config flag is off, so a household that doesn't use a
    /// feature sees no routes for it, and one that switches it on in settings gets them without a restart.
    /// </summary>
    public static WebApplication MapFeatureModules(this WebApplication app)
    {
        app.MapGroup(string.Empty).RequireFeature(FeatureFlags.TemperatureEnabled).MapTemperatureApi();
        app.MapGroup(string.Empty).RequireFeature(FeatureFlags.BloodSugarEnabled).MapBloodSugarApi();
        app.MapGroup(string.Empty).RequireFeature(FeatureFlags.ForecastEnabled).MapForecastApi();
        app.MapGroup(string.Empty).RequireFeature(FeatureFlags.AnchorsEnabled).MapAnchorApi();
        app.MapGroup(string.Empty).RequireFeature(FeatureFlags.PushEnabled).MapPushApi();
        return app;
    }
}
