namespace HomeSpeaker.Server2.Player;

/// <summary>
/// Stops the music after a number of minutes. Setting it again replaces the earlier timer; only the
/// latest one can fire, and <see cref="Cancel"/> always stops it.
/// </summary>
public sealed class SleepTimer : IDisposable
{
    public const int MinMinutes = 1;
    public const int MaxMinutes = 720;

    private readonly TimeProvider timeProvider;
    private readonly Action onExpired;
    private readonly Lock gate = new();
    private ITimer? timer;
    private DateTimeOffset? endsAt;
    private int generation;
    private bool disposed;

    public SleepTimer(TimeProvider timeProvider, Action onExpired)
    {
        this.timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        this.onExpired = onExpired ?? throw new ArgumentNullException(nameof(onExpired));
    }

    public bool IsActive
    {
        get
        {
            lock (gate)
            {
                return endsAt.HasValue;
            }
        }
    }

    public TimeSpan? Remaining
    {
        get
        {
            lock (gate)
            {
                if (endsAt is not { } end)
                {
                    return null;
                }

                var remaining = end - timeProvider.GetUtcNow();
                return remaining < TimeSpan.Zero ? TimeSpan.Zero : remaining;
            }
        }
    }

    /// <summary>Starts (or restarts) the timer.</summary>
    /// <exception cref="ArgumentOutOfRangeException">Unless <paramref name="minutes"/> is 1-720.</exception>
    public void Start(int minutes)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(minutes, MinMinutes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(minutes, MaxMinutes);

        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            reset();
            var mine = generation;
            var duration = TimeSpan.FromMinutes(minutes);
            endsAt = timeProvider.GetUtcNow() + duration;
            timer = timeProvider.CreateTimer(_ => fire(mine), state: null, duration, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Stops the timer; returns false when none was running.</summary>
    public bool Cancel()
    {
        lock (gate)
        {
            if (!endsAt.HasValue)
            {
                return false;
            }

            reset();
            return true;
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            reset();
        }
    }

    private void fire(int mine)
    {
        lock (gate)
        {
            // A timer that was replaced or cancelled after its callback was already on its way.
            if (mine != generation || disposed)
            {
                return;
            }

            reset();
        }

        onExpired();
    }

    // Callers hold gate. Bumping the generation is what stops a callback already in flight.
    private void reset()
    {
        generation++;
        timer?.Dispose();
        timer = null;
        endsAt = null;
    }
}
