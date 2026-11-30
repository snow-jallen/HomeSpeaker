namespace HomeSpeaker.Server2.Player;

/// <summary>How long <see cref="PlaybackEngine"/> waits before trying again.</summary>
public static class PlaybackBackoff
{
    /// <summary>The longest wait between retries of a song that keeps failing (e.g. the USB speaker is unplugged).</summary>
    public static readonly TimeSpan DeviceRetryMax = TimeSpan.FromSeconds(60);

    /// <summary>The wait between stream reconnects once the first few quick tries have failed.</summary>
    public static readonly TimeSpan StreamRetryMax = TimeSpan.FromSeconds(60);

    private static readonly TimeSpan deviceRetryFirst = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan[] streamDelays =
    [
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(15),
        TimeSpan.FromSeconds(30),
    ];

    /// <summary>5, 10, 20, 40, then 60 s for every later attempt (0-based).</summary>
    public static TimeSpan DeviceRetryDelay(int attempt)
    {
        if (attempt < 0)
        {
            attempt = 0;
        }

        // 5 s * 2^4 already passes the cap; don't shift further and overflow.
        var seconds = deviceRetryFirst.TotalSeconds * (1 << Math.Min(attempt, 4));
        return TimeSpan.FromSeconds(Math.Min(seconds, DeviceRetryMax.TotalSeconds));
    }

    /// <summary>2, 5, 15, 30, then 60 s for every later attempt (0-based).</summary>
    public static TimeSpan StreamReconnectDelay(int attempt) =>
        attempt >= 0 && attempt < streamDelays.Length ? streamDelays[attempt] : StreamRetryMax;
}
