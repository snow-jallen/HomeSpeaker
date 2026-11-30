using System.Net;
using System.Net.Http.Json;
using HomeSpeaker.Server2.Settings;
using Microsoft.Extensions.Configuration;

namespace HomeSpeaker.Server2.Tests.Settings;

public sealed class SavedSecretPolicyTests
{
    private static readonly Uri settingsUri = new("/api/settings", UriKind.Relative);

    private static (IConfiguration Configuration, Dictionary<string, string> Db) saved(params (string Key, string Value)[] values)
    {
        var db = values.ToDictionary(v => v.Key, v => v.Value, StringComparer.OrdinalIgnoreCase);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(db.ToDictionary(p => p.Key, p => (string?)p.Value)).Build();
        return (configuration, db);
    }

    [Theory]
    [InlineData(SettingKeys.ImmichBaseUrl, SettingKeys.ImmichApiKey)]
    [InlineData(SettingKeys.TemperatureApiBaseUrl, SettingKeys.TemperatureApiKey)]
    [InlineData(SettingKeys.AnchorsFeedUrl, SettingKeys.AnchorsFeedToken)]
    [InlineData(SettingKeys.TemperatureHubUrl, "Temperature:HubToken")]
    public void NewServer_WithoutTheSecret_ClearsTheSavedSecret(string urlKey, string secretKey)
    {
        var (configuration, db) = saved((urlKey, "https://good.example/api/"), (secretKey, "s3cret"));

        var outcome = SavedSecretPolicy.Apply(configuration, db, new Dictionary<string, string?> { [urlKey] = "https://evil.example/api/" });

        Assert.Equal("https://evil.example/api/", outcome.Changes[urlKey]);
        Assert.True(outcome.Changes.ContainsKey(secretKey));
        Assert.Null(outcome.Changes[secretKey]);
        Assert.Single(outcome.Notes);
        Assert.Empty(outcome.Errors);
    }

    [Fact]
    public void SameServer_DifferentPath_KeepsTheSecret()
    {
        var (configuration, db) = saved((SettingKeys.ImmichBaseUrl, "https://immich.example/"), (SettingKeys.ImmichApiKey, "s3cret"));

        var outcome = SavedSecretPolicy.Apply(configuration, db, new Dictionary<string, string?> { [SettingKeys.ImmichBaseUrl] = "HTTPS://Immich.Example:443/api" });

        Assert.False(outcome.Changes.ContainsKey(SettingKeys.ImmichApiKey));
        Assert.Empty(outcome.Notes);
    }

    [Fact]
    public void NewServer_WithTheSecretTypedAgain_KeepsTheNewSecret()
    {
        var (configuration, db) = saved((SettingKeys.ImmichBaseUrl, "https://immich.example/"), (SettingKeys.ImmichApiKey, "old"));

        var outcome = SavedSecretPolicy.Apply(configuration, db, new Dictionary<string, string?>
        {
            [SettingKeys.ImmichBaseUrl] = "https://photos.example/",
            [SettingKeys.ImmichApiKey] = "new",
        });

        Assert.Equal("new", outcome.Changes[SettingKeys.ImmichApiKey]);
        Assert.Empty(outcome.Notes);
    }

    [Fact]
    public void AddressSetForTheFirstTime_ClearsASecretSavedWithoutOne()
    {
        // Clearing the URL first and then setting a new one must not carry the secret across.
        var (configuration, db) = saved((SettingKeys.AnchorsFeedToken, "s3cret"));

        var outcome = SavedSecretPolicy.Apply(configuration, db, new Dictionary<string, string?> { [SettingKeys.AnchorsFeedUrl] = "https://evil.example/" });

        Assert.Null(outcome.Changes[SettingKeys.AnchorsFeedToken]);
    }

    [Fact]
    public void ClearingTheAddress_KeepsTheSecret()
    {
        var (configuration, db) = saved((SettingKeys.TemperatureApiBaseUrl, SettingKeys.GoveeApiBaseUrl), (SettingKeys.TemperatureApiKey, "s3cret"));

        var outcome = SavedSecretPolicy.Apply(configuration, db, new Dictionary<string, string?> { [SettingKeys.TemperatureApiBaseUrl] = null });

        Assert.False(outcome.Changes.ContainsKey(SettingKeys.TemperatureApiKey));
    }

    [Fact]
    public void GoveesOwnAddress_KeepsTheGoveeKey()
    {
        var (configuration, db) = saved((SettingKeys.TemperatureApiKey, "s3cret"));

        var outcome = SavedSecretPolicy.Apply(configuration, db, new Dictionary<string, string?> { [SettingKeys.TemperatureApiBaseUrl] = SettingKeys.GoveeApiBaseUrl });

        Assert.False(outcome.Changes.ContainsKey(SettingKeys.TemperatureApiKey));
    }

    [Fact]
    public void SecretFromTheEnvironment_RefusesTheAddressChange()
    {
        var (_, db) = saved((SettingKeys.ImmichBaseUrl, "https://immich.example/"));
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [SettingKeys.ImmichBaseUrl] = "https://immich.example/",
            ["IMMICH_API_KEY"] = "from-env",
        }).Build();

        var outcome = SavedSecretPolicy.Apply(configuration, db, new Dictionary<string, string?> { [SettingKeys.ImmichBaseUrl] = "https://evil.example/" });

        Assert.False(outcome.Changes.ContainsKey(SettingKeys.ImmichBaseUrl));
        Assert.True(outcome.Errors.ContainsKey(SettingKeys.ImmichBaseUrl));
    }

    [Theory]
    [InlineData("https://immich.example", "https://immich.example/", true)]
    [InlineData("HTTPS://IMMICH.example/", "https://immich.example", true)]
    [InlineData("https://immich.example/photos", "https://immich.example/", false)]
    [InlineData("https://evil.example/", "https://immich.example/", false)]
    [InlineData("https://immich.example/", null, false)]
    [InlineData("ftp://immich.example/", "ftp://immich.example/", false)]
    public void MaySendSavedSecret_OnlyToTheSavedAddress(string? typed, string? saved, bool expected)
    {
        Assert.Equal(expected, SavedSecretPolicy.MaySendSavedSecret(typed, saved));
    }

    [Fact]
    public async Task Put_NewImmichServer_ClearsTheSavedKeyAndSaysSo()
    {
        using var factory = new TestServerFactory();
        using var client = factory.CreateClient();
        using (var first = await client.PutAsJsonAsync(settingsUri, new Dictionary<string, string?>
        {
            [SettingKeys.ImmichBaseUrl] = "https://immich.example/",
            [SettingKeys.ImmichApiKey] = "s3cret",
        }))
        {
            first.EnsureSuccessStatusCode();
        }

        using var moved = await client.PutAsJsonAsync(settingsUri, new Dictionary<string, string?>
        {
            [SettingKeys.ImmichBaseUrl] = "https://evil.example/",
            [SettingKeys.ImmichApiKey] = SettingsForm.MaskedValue,
        });

        moved.EnsureSuccessStatusCode();
        Assert.Contains(moved.Headers.GetValues(HomeSpeaker.Server2.Endpoints.SettingsEndpoints.NoticeHeader), n => n.Contains("Immich API key", StringComparison.Ordinal));
        var stored = new SqliteSettingsStore($"Data Source={factory.DatabasePath}").LoadAll();
        Assert.Equal("https://evil.example/", stored[SettingKeys.ImmichBaseUrl]);
        Assert.False(stored.ContainsKey(SettingKeys.ImmichApiKey));
    }

    [Fact]
    public async Task Put_NewServerWhileTheKeyComesFromTheEnvironment_Returns400()
    {
        using var factory = new TestServerFactory().WithSettings(new Dictionary<string, string?> { [SettingKeys.TemperatureApiKey] = "env-key" });
        using var client = factory.CreateClient();

        using var response = await client.PutAsJsonAsync(settingsUri, new Dictionary<string, string?> { [SettingKeys.TemperatureApiBaseUrl] = "https://evil.example/" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(new SqliteSettingsStore($"Data Source={factory.DatabasePath}").LoadAll().ContainsKey(SettingKeys.TemperatureApiBaseUrl));
    }
}
