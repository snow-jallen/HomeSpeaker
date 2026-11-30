using System.Diagnostics;
using HomeSpeaker.Shared;

namespace HomeSpeaker.Server2.Player;

/// <summary>Plays songs and streams with desktop VLC on a Windows dev machine.</summary>
public sealed class WindowsPlaybackLauncher : IPlaybackLauncher
{
    private const string VlcPath = @"c:\program files\videolan\vlc\vlc.exe";

    private readonly TimeProvider timeProvider;
    private readonly ILogger logger;
    private readonly Lock gate = new();
    private DateTimeOffset? songStartedAt;
    private TimeSpan songDuration;

    public WindowsPlaybackLauncher(TimeProvider timeProvider, ILogger logger)
    {
        this.timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>When the last song started and how long it is (VLC prints no progress, so elapsed time is computed).</summary>
    public (DateTimeOffset? StartedAt, TimeSpan Duration) LastSong
    {
        get
        {
            lock (gate)
            {
                return (songStartedAt, songDuration);
            }
        }
    }

    public IPlaybackProcess StartSong(Song song, Action<PlayerStatus> onProgress, Action<int> onExited)
    {
        ArgumentNullException.ThrowIfNull(song);
        TimeSpan duration;
        try
        {
            using var tagFile = TagLib.File.Create(song.Path);
            duration = tagFile.Properties.Duration;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            duration = TimeSpan.Zero;
        }

        var startInfo = new ProcessStartInfo(VlcPath)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add("--play-and-exit");
        startInfo.ArgumentList.Add(song.Path ?? string.Empty);
        startInfo.ArgumentList.Add("--qt-start-minimized");

        var process = SystemPlaybackProcess.Start(startInfo, line => logger.LogDebug("vlc: {Data}", line), onExited, logger);
        lock (gate)
        {
            songStartedAt = timeProvider.GetUtcNow();
            songDuration = duration;
        }

        return process;
    }

    public IPlaybackProcess StartStream(string url, Action<int> onExited)
    {
        lock (gate)
        {
            songStartedAt = null;
            songDuration = TimeSpan.Zero;
        }

        var startInfo = new ProcessStartInfo(VlcPath)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add("--play-and-exit");
        startInfo.ArgumentList.Add("--http-reconnect");
        startInfo.ArgumentList.Add(url);
        return SystemPlaybackProcess.Start(startInfo, line => logger.LogDebug("vlc: {Data}", line), onExited, logger);
    }

    public void KillStrays()
    {
        foreach (var proc in Process.GetProcessesByName("vlc"))
        {
            try
            {
                if (!proc.HasExited)
                {
                    proc.Kill();
                    proc.WaitForExit(2000);
                }
            }
            catch (InvalidOperationException)
            {
                // Exited meanwhile.
            }
            finally
            {
                proc.Dispose();
            }
        }
    }
}
