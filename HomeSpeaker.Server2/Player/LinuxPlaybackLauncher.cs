using System.Diagnostics;
using HomeSpeaker.Shared;

namespace HomeSpeaker.Server2.Player;

/// <summary>Plays songs with sox <c>play</c> and streams with <c>cvlc</c> on the ALSA card <see cref="AudioDeviceDetector"/> picked.</summary>
public sealed class LinuxPlaybackLauncher : IPlaybackLauncher
{
    private readonly AudioDeviceDetector audioDeviceDetector;
    private readonly ILogger logger;

    public LinuxPlaybackLauncher(AudioDeviceDetector audioDeviceDetector, ILogger logger)
    {
        this.audioDeviceDetector = audioDeviceDetector ?? throw new ArgumentNullException(nameof(audioDeviceDetector));
        this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public IPlaybackProcess StartSong(Song song, Action<PlayerStatus> onProgress, Action<int> onExited)
    {
        ArgumentNullException.ThrowIfNull(song);
        var startInfo = new ProcessStartInfo("play")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add(song.Path ?? string.Empty);

        // sox/play picks its output device from AUDIODEV.
        if (audioDeviceDetector.SelectedCard is { } card)
        {
            startInfo.EnvironmentVariables["AUDIODEV"] = $"hw:{card}";
            logger.LogDebug("Using audio device: hw:{Card}", card);
        }

        return SystemPlaybackProcess.Start(startInfo, line =>
        {
            if (LinuxSoxMusicPlayer.TryParsePlayerOutput(line, out var status))
            {
                onProgress(status);
            }
        }, onExited, logger);
    }

    public IPlaybackProcess StartStream(string url, Action<int> onExited)
    {
        var startInfo = new ProcessStartInfo("cvlc")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        // Exit when the input ends (instead of idling silently) so PlaybackEngine can reconnect, and let
        // VLC's HTTP access module reconnect by itself first.
        startInfo.ArgumentList.Add("--play-and-exit");
        startInfo.ArgumentList.Add("--http-reconnect");
        if (audioDeviceDetector.SelectedCard is { } card)
        {
            startInfo.ArgumentList.Add("--aout=alsa");
            startInfo.ArgumentList.Add($"--alsa-audio-device=hw:{card}");
        }

        startInfo.ArgumentList.Add(url);
        return SystemPlaybackProcess.Start(startInfo, line => logger.LogDebug("vlc: {Data}", line), onExited, logger);
    }

    public void KillStrays()
    {
        foreach (var proc in Process.GetProcessesByName("play").Concat(Process.GetProcessesByName("vlc")))
        {
            try
            {
                if (!proc.HasExited)
                {
                    logger.LogDebug("Killing leftover {Name} process {Pid}", proc.ProcessName, proc.Id);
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
