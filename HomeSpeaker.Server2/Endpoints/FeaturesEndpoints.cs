using HomeSpeaker.Server2.Services;
using HomeSpeaker.Server2.Services.Photos;

namespace HomeSpeaker.Server2.Endpoints;

/// <summary><c>GET /api/features</c>: which optional modules this speaker has. The iOS app decodes new fields as optionals.</summary>
public static class FeaturesEndpoints
{
    public static IEndpointRouteBuilder MapFeaturesApi(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/features", (IConfiguration config, PhotoLibrary photos) => new
        {
            TemperatureEnabled = FeatureFlags.TemperatureEnabled(config),
            BloodSugarEnabled = FeatureFlags.BloodSugarEnabled(config),
            ForecastEnabled = FeatureFlags.ForecastEnabled(config),
            AnchorsEnabled = FeatureFlags.AnchorsEnabled(config),
            PushEnabled = FeatureFlags.PushEnabled(config),
            TemperatureUnit = TemperatureDisplay.UnitFrom(config) == TemperatureUnit.Celsius ? "C" : "F",
            PhotosEnabled = photos.Count > 0,
        })
            .WithName("GetFeatures")
            .WithTags("Features")
            .WithSummary("Which optional feature modules are on");

        return app;
    }
}
