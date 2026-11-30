namespace HomeSpeaker.Server2.Player;

/// <summary>A running player process (sox <c>play</c>, <c>cvlc</c>, VLC on Windows) as <see cref="PlaybackEngine"/> sees it.</summary>
public interface IPlaybackProcess : IDisposable
{
    /// <summary>Stops the process. Its exit callback is not invoked afterwards.</summary>
    void Kill();
}
