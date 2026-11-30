namespace HomeSpeaker.Server2.Player;

/// <summary>
/// Remembers the last volume read from the hardware so the many status pollers (SSE, Blazor circuits,
/// REST, the volume monitor) don't each spawn <c>amixer</c>. A value older than <c>maxAge</c> is refreshed,
/// one refresh at a time; a failed read keeps the last known value. <see cref="Set"/> takes effect at once.
/// </summary>
public sealed class VolumeCache
{
    private readonly TimeProvider timeProvider;
    private readonly TimeSpan maxAge;
    private readonly Func<Task<int?>> readHardware;
    private readonly Lock gate = new();
    private int? value;
    private DateTimeOffset readAt = DateTimeOffset.MinValue;
    private Task<int?>? inFlight;
    private int version;

    public VolumeCache(TimeProvider timeProvider, TimeSpan maxAge, Func<Task<int?>> readHardware)
    {
        this.timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        this.maxAge = maxAge;
        this.readHardware = readHardware ?? throw new ArgumentNullException(nameof(readHardware));
    }

    /// <summary>The last known level without reading the hardware, or null if it has never been known.</summary>
    public int? LastKnown
    {
        get
        {
            lock (gate)
            {
                return value;
            }
        }
    }

    public Task<int?> GetAsync()
    {
        lock (gate)
        {
            if (timeProvider.GetUtcNow() - readAt < maxAge)
            {
                return Task.FromResult(value);
            }

            if (inFlight is null)
            {
                // The version is taken now: a Set from here on is newer than whatever amixer reports.
                // Task.Run so a read that completes synchronously never re-enters this lock.
                var startVersion = version;
                inFlight = Task.Run(() => refreshAsync(startVersion));
            }

            return inFlight;
        }
    }

    /// <summary>The level was just changed; report it until the next refresh.</summary>
    public void Set(int level)
    {
        lock (gate)
        {
            value = level;
            readAt = timeProvider.GetUtcNow();
            version++;
        }
    }

    private async Task<int?> refreshAsync(int startVersion)
    {
        int? read = null;
        try
        {
            read = await readHardware().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The reader reports its own failures; keep the last known value.
        }

        lock (gate)
        {
            inFlight = null;

            // A Set that landed while amixer was running is newer than what amixer saw.
            if (version == startVersion)
            {
                if (read.HasValue)
                {
                    value = read;
                }

                // Also after a failure, so a missing device is retried every maxAge rather than on every poll.
                readAt = timeProvider.GetUtcNow();
            }

            return value;
        }
    }
}
