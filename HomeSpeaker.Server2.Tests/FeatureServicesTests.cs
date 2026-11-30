using System.Net;
using HomeSpeaker.Server2.Services;
using HomeSpeaker.Server2.Services.Anchors;
using HomeSpeaker.Server2.Services.BleTemperature;
using HomeSpeaker.Server2.Tests.Photos;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;

namespace HomeSpeaker.Server2.Tests;

public sealed class FeatureServicesTests
{
    [Theory]
    [InlineData(typeof(HealthAlertWorker))]
    [InlineData(typeof(BleTemperatureWorker))]
    [InlineData(typeof(RemoteAnchorPoller))]
    [InlineData(typeof(AnchorFeedSender))]
    public void Workers_AreRegisteredWhateverTheConfig(Type worker)
    {
        var services = new ServiceCollection().AddFeatureModules();

        Assert.Contains(services, d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == worker);
    }

    private static async Task<int> attemptsAsync(string clientName, HttpMethod method, HttpStatusCode answer)
    {
        var attempts = 0;
        var services = new ServiceCollection().AddLogging().AddFeatureModules();
        services.AddHttpClient(clientName).ConfigurePrimaryHttpMessageHandler(() => new FakeHttpMessageHandler((_, _) =>
        {
            Interlocked.Increment(ref attempts);
            return new HttpResponseMessage(answer);
        }));
        using var provider = services.BuildServiceProvider();
        using var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(clientName);

        using var response = await client.SendAsync(new HttpRequestMessage(method, new Uri("https://api.test/x")));
        return attempts;
    }

    [Fact]
    public async Task Get_IsRetriedOnServerErrors() =>
        Assert.Equal(3, await attemptsAsync(nameof(ForecastService), HttpMethod.Get, HttpStatusCode.ServiceUnavailable));

    [Fact]
    public async Task Post_IsNeverRetried() =>
        Assert.Equal(1, await attemptsAsync(nameof(TemperatureService), HttpMethod.Post, HttpStatusCode.ServiceUnavailable));

    [Fact]
    public async Task Govee_RateLimit_IsNotRetried() =>
        Assert.Equal(1, await attemptsAsync(nameof(TemperatureService), HttpMethod.Get, HttpStatusCode.TooManyRequests));

    [Theory]
    [InlineData(nameof(BloodSugarService))]
    [InlineData(nameof(TemperatureService))]
    [InlineData(nameof(ForecastService))]
    public void WidgetClients_HaveABoundedTimeout_RetriesIncluded(string clientName)
    {
        using var provider = new ServiceCollection().AddLogging().AddFeatureModules().BuildServiceProvider();

        var options = provider.GetRequiredService<IOptionsMonitor<HttpStandardResilienceOptions>>().Get(clientName + "-standard");

        Assert.Equal(FeatureServices.WidgetRequestTimeout, options.TotalRequestTimeout.Timeout);
        Assert.True(options.TotalRequestTimeout.Timeout <= TimeSpan.FromSeconds(15));
        Assert.True(options.AttemptTimeout.Timeout < options.TotalRequestTimeout.Timeout);
    }
}
