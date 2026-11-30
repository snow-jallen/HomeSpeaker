using HomeSpeaker.Server2.Services;
using HomeSpeaker.Server2.Services.LiveActivities;
using HomeSpeaker.Shared;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace HomeSpeaker.Server2.Tests;

public sealed class LiveActivityLimitsTests
{
    private readonly ManualTimeProvider time = new(DateTimeOffset.Parse("2026-10-14T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture));

    private static string token(int i) => i.ToString("x64", System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public void Registry_KeepsAtMost50_DroppingTheOldest()
    {
        var registry = new LiveActivityRegistry(time);
        for (var i = 0; i < LiveActivityRegistry.MaxRegistrations + 10; i++)
        {
            registry.Register($"activity-{i}", token(i));
            time.Advance(TimeSpan.FromSeconds(1));
        }

        var ids = registry.GetActive().Select(r => r.ActivityId).ToHashSet();
        Assert.Equal(LiveActivityRegistry.MaxRegistrations, ids.Count);
        Assert.DoesNotContain("activity-0", ids);
        Assert.DoesNotContain("activity-9", ids);
        Assert.Contains("activity-10", ids);
        Assert.Contains($"activity-{LiveActivityRegistry.MaxRegistrations + 9}", ids);
    }

    [Fact]
    public async Task Dispatcher_SendsAtMostFourPushesAtOnce()
    {
        var registry = new LiveActivityRegistry(time);
        for (var i = 0; i < 20; i++)
        {
            registry.Register($"activity-{i}", token(i));
        }

        var sender = new SlowSender();
        var options = new PushNotificationOptions
        {
            Enabled = true,
            Apns = new PushNotificationOptions.ApnsOptions { TeamId = "ABCDE12345", KeyId = "KEY1234567", Topic = "com.homespeaker.mobile", PrivateKeyBase64 = "unused" },
        };
        var dispatcher = new LiveActivityPushDispatcher(registry, sender, Options.Create(options), time, NullLogger<LiveActivityPushDispatcher>.Instance);
        var status = new PlayerStatusDto { StillPlaying = true, CurrentSong = new Song { SongId = 1, Name = "Song", Path = "/m/a.mp3" }, Volume = 40 };

        await dispatcher.ProcessAsync(new PlayerStatusSnapshot(status, time.GetUtcNow()), CancellationToken.None);

        Assert.Equal(20, sender.Sent);
        Assert.InRange(sender.Peak, 1, LiveActivityPushDispatcher.MaxParallelPushes);
    }

    private sealed class SlowSender : ILiveActivityPushSender
    {
        private int running;
        private int peak;
        private int sent;

        public int Peak => peak;

        public int Sent => sent;

        public async Task<PushNotificationSendResult> SendLiveActivityAsync(string pushToken, string payloadJson, int priority, CancellationToken cancellationToken = default)
        {
            var now = Interlocked.Increment(ref running);
            int seen;
            while ((seen = Volatile.Read(ref peak)) < now && Interlocked.CompareExchange(ref peak, now, seen) != seen)
            {
            }

            await Task.Delay(20, cancellationToken);
            Interlocked.Decrement(ref running);
            Interlocked.Increment(ref sent);
            return new PushNotificationSendResult(true);
        }
    }
}
