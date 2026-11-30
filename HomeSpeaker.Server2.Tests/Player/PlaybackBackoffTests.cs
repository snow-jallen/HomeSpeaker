using HomeSpeaker.Server2.Player;

namespace HomeSpeaker.Server2.Tests.Player;

public class PlaybackBackoffTests
{
    [Fact]
    public void DeviceRetry_DoublesUpToAMinute() =>
        Assert.Equal([5, 10, 20, 40, 60, 60, 60], Enumerable.Range(0, 7).Select(a => PlaybackBackoff.DeviceRetryDelay(a).TotalSeconds));

    [Fact]
    public void DeviceRetry_HugeAttemptDoesNotOverflow() =>
        Assert.Equal(TimeSpan.FromSeconds(60), PlaybackBackoff.DeviceRetryDelay(int.MaxValue));

    [Fact]
    public void StreamReconnect_FollowsTheSchedule() =>
        Assert.Equal([2, 5, 15, 30, 60, 60], Enumerable.Range(0, 6).Select(a => PlaybackBackoff.StreamReconnectDelay(a).TotalSeconds));
}
