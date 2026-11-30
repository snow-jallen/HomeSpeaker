using HomeSpeaker.Shared;

namespace HomeSpeaker.Server2.Player;

/// <summary>
/// The per-OS part of playback: how to start a song or a stream. <see cref="PlaybackEngine"/> owns
/// everything else (queue, sleep timer, retries). The exit callback is registered before the process
/// starts, so a process that dies instantly is still reported; it gets the exit code (-1 when unknown)
/// and must be raised on another thread, never from inside the Start call.
/// </summary>
public interface IPlaybackLauncher
{
    IPlaybackProcess StartSong(Song song, Action<PlayerStatus> onProgress, Action<int> onExited);

    IPlaybackProcess StartStream(string url, Action<int> onExited);

    /// <summary>Kills leftover player processes this launcher may have leaked. Called on a user Stop and on dispose.</summary>
    void KillStrays();
}
