using HomeSpeaker.Server2.Models;
using HomeSpeaker.Shared;

namespace HomeSpeaker.Server2.Services;

/// <summary>
/// The one shared picture of the speaker's player for every Blazor circuit. <see cref="PlayerStatePoller"/> is its
/// source (it polls while anyone listens and right after every player event); pages may also write what they just
/// read. Events are raised only when something really changed, so an idle speaker causes no re-renders at all.
/// </summary>
public class PlayerStateService
{
    private readonly Lock gate = new();
    private PlayerStatus? status;
    private bool repeatMode;
    private int volume = 50;
    private SongViewModel? upNext;
    private string queueSignature = string.Empty;
    private int queueCount;

    public PlayerStatus? Status => status;
    public bool RepeatMode => repeatMode;
    public int Volume => volume;

    /// <summary>The first song in the speaker's queue, or null when the queue is empty.</summary>
    public SongViewModel? UpNext => upNext;

    /// <summary>How many songs are queued after the current one.</summary>
    public int QueueCount => queueCount;

    /// <summary>Status, repeat mode or volume changed.</summary>
    public event Action? StateChanged;

    /// <summary>The speaker's queue changed (from this page or any other device, Siri, Autoplay...).</summary>
    public event Action? QueueChanged;

    /// <summary>Someone is listening, so <see cref="PlayerStatePoller"/> should keep the state fresh.</summary>
    public bool HasListeners => StateChanged is not null || QueueChanged is not null;

    public void UpdateStatus(PlayerStatus? newStatus)
    {
        var normalized = Normalize(newStatus);
        lock (gate)
        {
            if (Equals(status, normalized))
            {
                return;
            }

            status = normalized;
        }

        raise(StateChanged);
    }

    public void UpdateRepeatMode(bool newRepeatMode)
    {
        lock (gate)
        {
            if (repeatMode == newRepeatMode)
            {
                return;
            }

            repeatMode = newRepeatMode;
        }

        raise(StateChanged);
    }

    public void UpdateVolume(int newVolume)
    {
        lock (gate)
        {
            if (volume == newVolume)
            {
                return;
            }

            volume = newVolume;
        }

        raise(StateChanged);
    }

    /// <summary>Records the queue; raises <see cref="QueueChanged"/> only when its songs or their order changed.</summary>
    public void UpdateQueue(IReadOnlyList<Song> queue)
    {
        ArgumentNullException.ThrowIfNull(queue);
        var signature = QueueSignature(queue);
        lock (gate)
        {
            if (string.Equals(queueSignature, signature, StringComparison.Ordinal))
            {
                return;
            }

            queueSignature = signature;
            queueCount = queue.Count;
            upNext = queue.Count > 0 ? queue[0].ToSongViewModel() : null;
        }

        raise(QueueChanged);
    }

    /// <summary>
    /// Rounds the parts that tick (elapsed, remaining, percent) so two reads a few milliseconds apart compare equal;
    /// a page writing what it just read then changes nothing.
    /// </summary>
    public static PlayerStatus? Normalize(PlayerStatus? status) => status is null
        ? null
        : status with
        {
            Elapsed = TimeSpan.FromSeconds(Math.Floor(status.Elapsed.TotalSeconds)),
            Remaining = TimeSpan.FromSeconds(Math.Floor(status.Remaining.TotalSeconds)),
            PercentComplete = Math.Round(status.PercentComplete, 3),
        };

    /// <summary>Identifies a queue by its songs in order.</summary>
    public static string QueueSignature(IReadOnlyList<Song> queue)
    {
        ArgumentNullException.ThrowIfNull(queue);
        return string.Join('\n', queue.Select(s => string.Concat(s.SongId.ToString(System.Globalization.CultureInfo.InvariantCulture), "|", s.Path)));
    }

    private static void raise(Action? handlers)
    {
        if (handlers is null)
        {
            return;
        }

        // One misbehaving subscriber (a disposed circuit) must not stop the others from hearing about the change.
        foreach (var handler in handlers.GetInvocationList().Cast<Action>())
        {
            try
            {
                handler();
            }
            catch (ObjectDisposedException)
            {
                // That circuit is gone; it unsubscribes when its scope finishes disposing.
            }
        }
    }
}
