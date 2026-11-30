using System.Net;
using System.Text.Json;
using HomeSpeaker.Server2.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace HomeSpeaker.Server2.Tests;

/// <summary>
/// Feature endpoints are always mapped and gated per request, so a setting saved while the app runs (what /settings
/// and /setup do) switches the API on and off at once, in step with /api/features.
/// </summary>
public sealed class FeatureGateRuntimeTests
{
    private static async Task<HttpStatusCode> deleteAsync(HttpClient client, string path)
    {
        using var response = await client.DeleteAsync(new Uri(path, UriKind.Relative));
        return response.StatusCode;
    }

    private static async Task<bool> featureAsync(HttpClient client, string name)
    {
        using var json = JsonDocument.Parse(await client.GetStringAsync(new Uri("/api/features", UriKind.Relative)));
        return json.RootElement.GetProperty(name).GetBoolean();
    }

    [Fact]
    public async Task Forecast_LocationSavedAtRuntime_ApiAppearsWithoutRestart_AndGoesAgain()
    {
        using var factory = new TestServerFactory();
        using var client = factory.CreateClient();
        var settings = factory.Services.GetRequiredService<ISettingsWriter>();

        Assert.Equal(HttpStatusCode.NotFound, await deleteAsync(client, "/api/forecast/cache"));

        settings.Save(new Dictionary<string, string?> { [SettingKeys.ForecastLatitude] = "40.5", [SettingKeys.ForecastLongitude] = "-111.9" });

        Assert.True(await featureAsync(client, "forecastEnabled"));
        Assert.Equal(HttpStatusCode.OK, await deleteAsync(client, "/api/forecast/cache"));

        settings.Save(new Dictionary<string, string?> { [SettingKeys.ForecastLatitude] = null, [SettingKeys.ForecastLongitude] = null });

        Assert.False(await featureAsync(client, "forecastEnabled"));
        Assert.Equal(HttpStatusCode.NotFound, await deleteAsync(client, "/api/forecast/cache"));
    }

    [Fact]
    public async Task BloodSugar_NightscoutSavedAtRuntime_ApiAppearsWithoutRestart()
    {
        using var factory = new TestServerFactory();
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.NotFound, await deleteAsync(client, "/api/bloodsugar/cache"));

        factory.Services.GetRequiredService<ISettingsWriter>().Save(new Dictionary<string, string?> { [SettingKeys.NightscoutUrl] = "https://ns.example" });

        Assert.True(await featureAsync(client, "bloodSugarEnabled"));
        Assert.Equal(HttpStatusCode.OK, await deleteAsync(client, "/api/bloodsugar/cache"));
    }

    [Fact]
    public async Task Temperature_BluetoothChosenAtRuntime_ApiAppearsWithoutRestart()
    {
        using var factory = new TestServerFactory();
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.NotFound, await deleteAsync(client, "/api/temperature/cache"));

        factory.Services.GetRequiredService<ISettingsWriter>().Save(new Dictionary<string, string?> { [SettingKeys.TemperatureSource] = "bluetooth" });

        Assert.True(await featureAsync(client, "temperatureEnabled"));
        Assert.Equal(HttpStatusCode.OK, await deleteAsync(client, "/api/temperature/cache"));
    }

    [Fact]
    public async Task Anchors_SwitchedOnAndOffAtRuntime_BoardFollows()
    {
        using var factory = new TestServerFactory();
        using var client = factory.CreateClient();
        var settings = factory.Services.GetRequiredService<ISettingsWriter>();

        using (var before = await client.GetAsync(new Uri("/api/anchors/board", UriKind.Relative)))
        {
            Assert.Equal(HttpStatusCode.NotFound, before.StatusCode);
        }

        settings.Save(new Dictionary<string, string?> { [SettingKeys.Anchors] = "true" });
        using (var on = await client.GetAsync(new Uri("/api/anchors/board", UriKind.Relative)))
        {
            Assert.Equal(HttpStatusCode.OK, on.StatusCode);
        }

        settings.Save(new Dictionary<string, string?> { [SettingKeys.Anchors] = null });
        using var off = await client.GetAsync(new Uri("/api/anchors/board", UriKind.Relative));
        Assert.Equal(HttpStatusCode.NotFound, off.StatusCode);
    }

    [Fact]
    public async Task NightscoutUrlEndpoint_IsGone()
    {
        using var factory = new TestServerFactory().WithSettings(new Dictionary<string, string?> { [SettingKeys.NightscoutUrl] = "https://ns.example/?token=secret" });
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/ns", UriKind.Relative));

        Assert.DoesNotContain("secret", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }
}
