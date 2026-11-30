using System.Net;
using HomeSpeaker.Server2.Settings;

namespace HomeSpeaker.Server2.Tests.Settings;

public sealed class PinAttemptLimiterTests
{
    private static (PinAttemptLimiter Limiter, ManualTimeProvider Time) create()
    {
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        return (new PinAttemptLimiter(time), time);
    }

    private static void fail(PinAttemptLimiter limiter, string client, int times = 1)
    {
        for (var i = 0; i < times; i++)
        {
            Assert.True(limiter.TryReserve(client));
            limiter.Complete(client, correct: false);
        }
    }

    [Fact]
    public void FiveFailures_Locks()
    {
        var (limiter, _) = create();
        fail(limiter, "a", 4);

        Assert.False(limiter.IsLocked("a"));
        fail(limiter, "a");
        Assert.True(limiter.IsLocked("a"));
        Assert.False(limiter.TryReserve("a"));
        Assert.False(limiter.IsLocked("b"));
    }

    [Fact]
    public void LockExpiresAfter60Seconds()
    {
        var (limiter, time) = create();
        fail(limiter, "a", 5);

        time.Advance(TimeSpan.FromSeconds(59));
        Assert.True(limiter.IsLocked("a"));
        time.Advance(TimeSpan.FromSeconds(2));
        Assert.False(limiter.IsLocked("a"));
        Assert.True(limiter.TryReserve("a"));
    }

    [Fact]
    public void Success_ClearsFailures()
    {
        var (limiter, _) = create();
        fail(limiter, "a", 4);

        Assert.True(limiter.TryReserve("a"));
        limiter.Complete("a", correct: true);
        fail(limiter, "a");

        Assert.False(limiter.IsLocked("a"));
    }

    [Fact]
    public void FailuresOlderThan60Seconds_DoNotCount()
    {
        var (limiter, time) = create();
        fail(limiter, "a", 4);

        time.Advance(TimeSpan.FromSeconds(61));
        fail(limiter, "a");

        Assert.False(limiter.IsLocked("a"));
    }

    [Fact]
    public void InFlightGuesses_CountAgainstTheLimit()
    {
        var (limiter, _) = create();
        fail(limiter, "a", 2);

        // Three more can start; a fourth would be the sixth guess in the window.
        Assert.True(limiter.TryReserve("a"));
        Assert.True(limiter.TryReserve("a"));
        Assert.True(limiter.TryReserve("a"));
        Assert.False(limiter.TryReserve("a"));
    }

    [Fact]
    public void ACheckThatNeverRan_GivesItsSlotBack()
    {
        var (limiter, _) = create();
        for (var i = 0; i < PinAttemptLimiter.MaxFailures; i++)
        {
            Assert.True(limiter.TryReserve("a"));
        }

        Assert.False(limiter.TryReserve("a"));
        limiter.Complete("a", correct: null);
        Assert.True(limiter.TryReserve("a"));
        Assert.False(limiter.IsLocked("a"));
    }

    [Fact]
    public void ThirtyFailuresAcrossClients_LockEveryone()
    {
        var (limiter, time) = create();
        for (var i = 0; i < PinAttemptLimiter.GlobalMaxFailures; i++)
        {
            fail(limiter, $"10.0.0.{i}");
        }

        Assert.True(limiter.IsLocked("10.0.1.1"));
        Assert.False(limiter.TryReserve("10.0.1.1"));

        time.Advance(TimeSpan.FromSeconds(61));
        Assert.True(limiter.TryReserve("10.0.1.1"));
    }

    [Fact]
    public void ExpiredClients_AreEvicted()
    {
        var (limiter, time) = create();
        for (var i = 0; i < 20; i++)
        {
            fail(limiter, $"10.0.0.{i}");
        }

        Assert.Equal(20, limiter.TrackedClients);
        time.Advance(TimeSpan.FromSeconds(61));
        Assert.True(limiter.TryReserve("10.0.9.9"));
        Assert.Equal(1, limiter.TrackedClients);
    }

    [Fact]
    public async Task ParallelGuesses_OnlyFiveAreChecked()
    {
        var (limiter, _) = create();
        var checkedCount = 0;
        using var start = new ManualResetEventSlim(false);

        var guesses = Enumerable.Range(0, 40).Select(_ => Task.Run(() => limiter.CheckAsync("a", () =>
        {
            Interlocked.Increment(ref checkedCount);
            start.Wait(TimeSpan.FromSeconds(5));
            return false;
        }))).ToList();

        // Let every guess reach the limiter before any hash finishes.
        await Task.Delay(200);
        start.Set();
        var results = await Task.WhenAll(guesses);

        Assert.Equal(PinAttemptLimiter.MaxFailures, checkedCount);
        Assert.Equal(PinAttemptLimiter.MaxFailures, results.Count(r => r == PinCheckResult.Wrong));
        Assert.Equal(40 - PinAttemptLimiter.MaxFailures, results.Count(r => r == PinCheckResult.Locked));
        Assert.True(limiter.IsLocked("a"));
    }

    [Fact]
    public async Task AtMostTwoChecksRunAtOnce()
    {
        var (limiter, _) = create();
        var running = 0;
        var peak = 0;

        var guesses = Enumerable.Range(0, 20).Select(i => Task.Run(() => limiter.CheckAsync($"10.0.0.{i}", () =>
        {
            var now = Interlocked.Increment(ref running);
            interlockedMax(ref peak, now);
            Thread.Sleep(20);
            Interlocked.Decrement(ref running);
            return false;
        }))).ToList();
        await Task.WhenAll(guesses);

        Assert.InRange(peak, 1, PinAttemptLimiter.MaxConcurrentChecks);
    }

    [Fact]
    public async Task CheckAsync_CorrectPin_ReturnsCorrect()
    {
        var (limiter, _) = create();

        Assert.Equal(PinCheckResult.Correct, await limiter.CheckAsync("a", () => true));
        Assert.Equal(PinCheckResult.Wrong, await limiter.CheckAsync("a", () => false));
    }

    [Theory]
    [InlineData("192.168.1.20", "192.168.1.20")]
    [InlineData("::ffff:192.168.1.20", "192.168.1.20")]
    [InlineData("2001:db8:1:2:aaaa:bbbb:cccc:dddd", "2001:db8:1:2::/64")]
    [InlineData("2001:db8:1:2::1", "2001:db8:1:2::/64")]
    public void ClientKey_GroupsIpv6By64(string address, string expected)
    {
        Assert.Equal(expected, PinAttemptLimiter.ClientKey(IPAddress.Parse(address)));
    }

    private static void interlockedMax(ref int target, int value)
    {
        int current;
        while ((current = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, current) != current)
        {
        }
    }
}
