using HomeSpeaker.Server2.Player;
using HomeSpeaker.Shared;

namespace HomeSpeaker.Server2.Tests.Player;

/// <summary>Records what <see cref="PlaybackEngine"/> starts; tests end the processes by hand.</summary>
internal sealed class FakeLauncher : IPlaybackLauncher
{
    public List<FakeProcess> Started { get; } = [];

    public int StartAttempts { get; private set; }

    public int StrayKills { get; private set; }

    /// <summary>When set, starting anything throws this (e.g. the player binary is missing).</summary>
    public Exception? StartFailure { get; set; }

    public FakeProcess Last => Started[^1];

    public IPlaybackProcess StartSong(Song song, Action<PlayerStatus> onProgress, Action<int> onExited)
    {
        StartAttempts++;
        if (StartFailure is not null)
        {
            throw StartFailure;
        }

        var process = new FakeProcess(song.Path!, isStream: false, onExited, onProgress);
        lock (Started)
        {
            Started.Add(process);
        }

        return process;
    }

    public IPlaybackProcess StartStream(string url, Action<int> onExited)
    {
        StartAttempts++;
        if (StartFailure is not null)
        {
            throw StartFailure;
        }

        var process = new FakeProcess(url, isStream: true, onExited, _ => { });
        lock (Started)
        {
            Started.Add(process);
        }

        return process;
    }

    public void KillStrays() => StrayKills++;
}
