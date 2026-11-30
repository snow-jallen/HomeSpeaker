using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using HomeSpeaker.Server2.Settings;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace HomeSpeaker.Server2.Tests.Settings;

/// <summary>The admin cookie: tied to the PIN it was unlocked with, 7 days sliding, Secure over HTTPS, 401 for the API.</summary>
public sealed partial class AdminCookieTests
{
    private static readonly Uri adminCheck = new("/admin-check", UriKind.Relative);

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"")]
    private static partial Regex tokenRegex();

    [GeneratedRegex("expires=([^;]+)", RegexOptions.IgnoreCase)]
    private static partial Regex expiresRegex();

    private static void setPin(TestServerFactory factory, string pin) =>
        factory.Services.GetRequiredService<ISettingsWriter>().Save(new Dictionary<string, string?> { [AdminPin.ConfigKey] = AdminPin.Hash(pin) });

    private static async Task<HttpResponseMessage> unlock(HttpClient client, string pin)
    {
        var page = await client.GetStringAsync(new Uri("/unlock", UriKind.Relative));
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["pin"] = pin,
            ["returnUrl"] = "/settings",
            ["__RequestVerificationToken"] = WebUtility.HtmlDecode(tokenRegex().Match(page).Groups[1].Value),
        });
        return await client.PostAsync(new Uri("/api/admin/unlock", UriKind.Relative), form);
    }

    private static string adminCookie(HttpResponseMessage response) =>
        response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("hs-admin=", StringComparison.Ordinal));

    [Fact]
    public async Task ChangingThePin_EndsExistingSessions()
    {
        using var factory = new TestServerFactory();
        setPin(factory, "1234");
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var unlocked = await unlock(client, "1234");
        using (var before = await client.GetAsync(adminCheck))
        {
            Assert.Equal(HttpStatusCode.NoContent, before.StatusCode);
        }

        setPin(factory, "5678");

        using var after = await client.GetAsync(adminCheck);
        Assert.Equal(HttpStatusCode.Redirect, after.StatusCode);
    }

    [Fact]
    public async Task ResettingThePin_ThenSettingItAgain_EndsExistingSessions()
    {
        using var factory = new TestServerFactory();
        setPin(factory, "1234");
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var unlocked = await unlock(client, "1234");

        factory.Services.GetRequiredService<ISettingsWriter>().Save(new Dictionary<string, string?> { [AdminPin.ConfigKey] = null });
        setPin(factory, "1234");

        using var after = await client.GetAsync(adminCheck);
        Assert.Equal(HttpStatusCode.Redirect, after.StatusCode);
    }

    [Fact]
    public async Task Cookie_Lasts7Days_AndIsNotSecureOverHttp()
    {
        using var factory = new TestServerFactory();
        setPin(factory, "1234");
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        using var response = await unlock(client, "1234");

        var cookie = adminCookie(response);
        var expires = DateTimeOffset.Parse(expiresRegex().Match(cookie).Groups[1].Value, CultureInfo.InvariantCulture);
        Assert.InRange(expires - DateTimeOffset.UtcNow, TimeSpan.FromDays(6.9), TimeSpan.FromDays(7.1));
        Assert.DoesNotContain("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Cookie_IsSecureOverHttps()
    {
        using var factory = new TestServerFactory();
        setPin(factory, "1234");
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, BaseAddress = new Uri("https://localhost") });

        using var response = await unlock(client, "1234");

        Assert.Contains("secure", adminCookie(response), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ApiRoute_WithPinAndNoCookie_Returns401NotARedirect()
    {
        using var factory = new TestServerFactory();
        setPin(factory, "1234");
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        using var response = await client.GetAsync(new Uri("/api/settings", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task UnlockFlood_IsLimitedEvenInParallel()
    {
        using var factory = new TestServerFactory();
        setPin(factory, "1234");
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await client.GetStringAsync(new Uri("/unlock", UriKind.Relative)); // one antiforgery cookie for every guess

        var responses = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => unlock(client, "0000")));

        var wrong = responses.Count(r => r.Headers.Location?.OriginalString.Contains("error=1", StringComparison.Ordinal) == true);
        Assert.InRange(wrong, 1, PinAttemptLimiter.MaxFailures);
        foreach (var response in responses)
        {
            response.Dispose();
        }

        using var correct = await unlock(client, "1234");
        Assert.Contains("error=locked", correct.Headers.Location?.OriginalString, StringComparison.Ordinal);
    }
}
