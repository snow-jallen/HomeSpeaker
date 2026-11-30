using System.Security.Claims;
using HomeSpeaker.Server2.Settings;

namespace HomeSpeaker.Server2.Tests.Settings;

public sealed class AdminSessionTests
{
    private static readonly DateTimeOffset now = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly string hash = AdminPin.Hash("123456");

    [Fact]
    public void FreshSession_ForTheCurrentPin_IsCurrent()
    {
        Assert.True(AdminSession.IsCurrent(AdminSession.CreatePrincipal(hash, now), hash, now));
    }

    [Fact]
    public void ChangedPin_EndsTheSession()
    {
        var session = AdminSession.CreatePrincipal(hash, now);

        Assert.False(AdminSession.IsCurrent(session, AdminPin.Hash("123456"), now)); // same PIN, new salt: a new hash
        Assert.False(AdminSession.IsCurrent(session, null, now));
    }

    [Fact]
    public void Session_EndsAfter30DaysEvenWhenUsed()
    {
        var session = AdminSession.CreatePrincipal(hash, now);

        Assert.True(AdminSession.IsCurrent(session, hash, now + TimeSpan.FromDays(29)));
        Assert.False(AdminSession.IsCurrent(session, hash, now + TimeSpan.FromDays(31)));
    }

    [Fact]
    public void SessionWithoutClaims_IsNotCurrent()
    {
        var legacy = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "admin")], AdminPinHandler.SchemeName));
        var otherScheme = new ClaimsPrincipal(new ClaimsIdentity(AdminSession.CreatePrincipal(hash, now).Claims, "Other"));

        Assert.False(AdminSession.IsCurrent(legacy, hash, now));
        Assert.False(AdminSession.IsCurrent(otherScheme, hash, now));
        Assert.False(AdminSession.IsCurrent(new ClaimsPrincipal(new ClaimsIdentity()), hash, now));
    }

    [Fact]
    public void SessionIssuedInTheFuture_IsNotCurrent()
    {
        Assert.False(AdminSession.IsCurrent(AdminSession.CreatePrincipal(hash, now + TimeSpan.FromHours(1)), hash, now));
    }
}
