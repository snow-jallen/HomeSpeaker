using HomeSpeaker.Server2.Player;
using HomeSpeaker.Shared;

namespace HomeSpeaker.Server2.Tests.Player;

internal sealed class FakeProcess(string target, bool isStream, Action<int> onExited, Action<PlayerStatus> onProgress) : IPlaybackProcess
{
    public string Target { get; } = target;

    public bool IsStream { get; } = isStream;

    public bool Killed { get; private set; }

    public bool Disposed { get; private set; }

    /// <summary>The process ends by itself (song finished, device gone, stream dropped).</summary>
    public void Exit(int exitCode) => onExited(exitCode);

    public void Report(PlayerStatus status) => onProgress(status);

    public void Kill() => Killed = true;

    public void Dispose() => Disposed = true;
}
