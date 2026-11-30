using System.Net;
using System.Net.Sockets;

namespace HomeSpeaker.Server2.Settings;

/// <summary>
/// Throttles PIN guesses. Per client (an IPv4 address, or an IPv6 /64 so one host can't rotate addresses), 5 failures
/// within 60 s lock it out for 60 s; across all clients, 30 failures within 60 s lock everyone out for 60 s. A guess
/// takes its slot before the PIN is checked, so parallel guesses can't slip past the limit while the hash runs, and at
/// most <see cref="MaxConcurrentChecks"/> hashes run at once so a flood can't tie up the Pi. Kept in memory, so a
/// restart clears it.
/// </summary>
public sealed class PinAttemptLimiter : IDisposable
{
    public const int MaxFailures = 5;
    public const int GlobalMaxFailures = 30;
    public const int MaxConcurrentChecks = 2;
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(60);

    private readonly TimeProvider timeProvider;
    private readonly Lock gate = new();
    private readonly Dictionary<string, State> clients = new(StringComparer.Ordinal);
    private readonly Queue<DateTimeOffset> globalFailures = new();
    private readonly SemaphoreSlim checks = new(MaxConcurrentChecks, MaxConcurrentChecks);
    private int globalInFlight;
    private DateTimeOffset globalLockedUntil;
    private DateTimeOffset nextSweep;

    public PinAttemptLimiter(TimeProvider timeProvider) => this.timeProvider = timeProvider;

    /// <summary>How many clients are tracked (for tests: expired entries are evicted).</summary>
    public int TrackedClients
    {
        get
        {
            lock (gate)
            {
                return clients.Count;
            }
        }
    }

    /// <summary>The limiter key for a client address: the IPv4 address, or the /64 an IPv6 address is in.</summary>
    public static string ClientKey(IPAddress? address)
    {
        if (address is null)
        {
            return "unknown";
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return address.ToString();
        }

        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes) + "/64";
    }

    /// <summary>True while this client, or everyone, is locked out.</summary>
    public bool IsLocked(string clientKey)
    {
        var now = timeProvider.GetUtcNow();
        lock (gate)
        {
            return globalLockedUntil > now || (clients.TryGetValue(clientKey, out var state) && state.LockedUntil > now);
        }
    }

    /// <summary>
    /// Checks a guess with <paramref name="verify"/> unless the client or everyone is locked out, or the client already has
    /// as many guesses running as it has failures left.
    /// </summary>
    public async Task<PinCheckResult> CheckAsync(string clientKey, Func<bool> verify, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(clientKey);
        ArgumentNullException.ThrowIfNull(verify);
        if (!TryReserve(clientKey))
        {
            return PinCheckResult.Locked;
        }

        bool? correct = null;
        try
        {
            await checks.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                correct = verify();
            }
            finally
            {
                checks.Release();
            }
        }
        finally
        {
            Complete(clientKey, correct);
        }

        return correct == true ? PinCheckResult.Correct : PinCheckResult.Wrong;
    }

    /// <summary>Takes a guess slot for the client; false (nothing taken) when it, or everyone, is out of guesses.</summary>
    public bool TryReserve(string clientKey)
    {
        ArgumentNullException.ThrowIfNull(clientKey);
        var now = timeProvider.GetUtcNow();
        lock (gate)
        {
            sweep(now);
            pruneGlobal(now);
            if (globalLockedUntil > now || globalFailures.Count + globalInFlight >= GlobalMaxFailures)
            {
                return false;
            }

            if (clients.TryGetValue(clientKey, out var state))
            {
                state.Prune(now);
                if (state.LockedUntil > now || state.Failures.Count + state.InFlight >= MaxFailures)
                {
                    return false;
                }
            }
            else
            {
                state = new State();
                clients[clientKey] = state;
            }

            state.InFlight++;
            globalInFlight++;
            return true;
        }
    }

    /// <summary>
    /// Gives back a slot taken by <see cref="TryReserve"/>: <c>true</c> clears the client's failures, <c>false</c> counts a
    /// failure, null (the check never ran) counts nothing.
    /// </summary>
    public void Complete(string clientKey, bool? correct)
    {
        ArgumentNullException.ThrowIfNull(clientKey);
        var now = timeProvider.GetUtcNow();
        lock (gate)
        {
            globalInFlight = Math.Max(0, globalInFlight - 1);
            if (!clients.TryGetValue(clientKey, out var state))
            {
                return;
            }

            state.InFlight = Math.Max(0, state.InFlight - 1);
            if (correct == true)
            {
                state.Failures.Clear();
                state.LockedUntil = default;
                return;
            }

            if (correct is null)
            {
                return;
            }

            state.Prune(now);
            state.Failures.Add(now);
            if (state.Failures.Count >= MaxFailures)
            {
                state.LockedUntil = now + Window;
                state.Failures.Clear();
            }

            pruneGlobal(now);
            globalFailures.Enqueue(now);
            if (globalFailures.Count >= GlobalMaxFailures)
            {
                globalLockedUntil = now + Window;
                globalFailures.Clear();
            }
        }
    }

    private void pruneGlobal(DateTimeOffset now)
    {
        while (globalFailures.TryPeek(out var oldest) && now - oldest >= Window)
        {
            globalFailures.Dequeue();
        }
    }

    // Drops clients with nothing running, no recent failures and no lockout, at most once a window.
    private void sweep(DateTimeOffset now)
    {
        if (now < nextSweep)
        {
            return;
        }

        nextSweep = now + Window;
        foreach (var (key, state) in clients.ToList())
        {
            state.Prune(now);
            if (state.InFlight == 0 && state.Failures.Count == 0 && state.LockedUntil <= now)
            {
                clients.Remove(key);
            }
        }
    }

    public void Dispose() => checks.Dispose();

    private sealed class State
    {
        public List<DateTimeOffset> Failures { get; } = [];

        public int InFlight { get; set; }

        public DateTimeOffset LockedUntil { get; set; }

        public void Prune(DateTimeOffset now) => Failures.RemoveAll(t => now - t >= Window);
    }
}
