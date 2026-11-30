namespace HomeSpeaker.Server2.Services.Ui;

/// <summary>
/// Per-circuit queue of short messages ("Added 12 songs to the queue", "Couldn't reach the speaker")
/// shown by <c>ToastHost</c> in the main layout. Components report the outcome of a command here
/// instead of logging it silently or turning an error into an empty state.
/// </summary>
public sealed class ToastState
{
    private static readonly TimeSpan infoDuration = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan errorDuration = TimeSpan.FromSeconds(6);

    private readonly ILogger<ToastState> logger;
    private readonly Lock gate = new();
    private readonly List<Toast> toasts = [];
    private long nextId;

    public ToastState(ILogger<ToastState> logger)
    {
        this.logger = logger;
    }

    /// <summary>Raised (on any thread) whenever a toast is added or removed.</summary>
    public event Action? Changed;

    public IReadOnlyList<Toast> Current
    {
        get
        {
            lock (gate)
            {
                return [.. toasts];
            }
        }
    }

    public void Show(string message) => add(message, ToastKind.Info, infoDuration);

    public void Error(string message) => add(message, ToastKind.Error, errorDuration);

    public void Dismiss(long id)
    {
        bool removed;
        lock (gate)
        {
            removed = toasts.RemoveAll(t => t.Id == id) > 0;
        }

        if (removed)
        {
            Changed?.Invoke();
        }
    }

    /// <summary>
    /// Runs a UI command, showing <paramref name="success"/> when it completes and an error toast
    /// (instead of an unhandled exception that would tear down the Blazor circuit) when it throws.
    /// Returns true when the command succeeded.
    /// </summary>
    public async Task<bool> RunAsync(Func<Task> action, string? success = null, string failure = "That didn't work")
    {
        ArgumentNullException.ThrowIfNull(action);
        try
        {
            await action();
            if (!string.IsNullOrEmpty(success))
            {
                Show(success);
            }

            return true;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "UI command failed: {Failure}", failure);
            Error(failure);
            return false;
        }
    }

    private void add(string message, ToastKind kind, TimeSpan duration)
    {
        Toast toast;
        lock (gate)
        {
            toast = new Toast(++nextId, message, kind, duration);
            toasts.Add(toast);
            if (toasts.Count > 3)
            {
                toasts.RemoveAt(0);
            }
        }

        Changed?.Invoke();
    }
}
