using System.Diagnostics;
using System.Globalization;
using HomeSpeaker.Server2.Services.Loudness;
using HomeSpeaker.Shared;

namespace HomeSpeaker.Server2.Player;

/// <summary>Plays songs with sox <c>play</c> and streams with <c>cvlc</c> on the ALSA card <see cref="AudioDeviceDetector"/> picked.</summary>
public sealed class LinuxPlaybackLauncher : IPlaybackLauncher
{
    private readonly AudioDeviceDetector audioDeviceDetector;
    private readonly ILogger logger;
    private readonly IVolumeLeveler leveler;

    public LinuxPlaybackLauncher(AudioDeviceDetector audioDeviceDetector, ILogger logger, IVolumeLeveler? leveler = null)
    {
        this.leveler = leveler ?? NoVolumeLeveler.Instance;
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
        foreach (var argument in SongArguments(song.Path, leveler.SongGainDb(song.Path)))
        {
            startInfo.ArgumentList.Add(argument);
        }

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

        foreach (var argument in StreamArguments(url, audioDeviceDetector.SelectedCard, leveler.NormalizeStreams))
        {
            startInfo.ArgumentList.Add(argument);
        }

        return SystemPlaybackProcess.Start(startInfo, line => logger.LogDebug("vlc: {Data}", line), onExited, logger);
    }

    /// <summary>sox arguments for a song: the file, then the <c>gain</c> effect (dB) that evens its loudness out, when it has one.</summary>
    public static IReadOnlyList<string> SongArguments(string? path, double? gainDb)
    {
        var arguments = new List<string> { path ?? string.Empty };
        if (gainDb is { } gain)
        {
            arguments.Add("gain");
            arguments.Add(gain.ToString("0.0", CultureInfo.InvariantCulture));
        }

        return arguments;
    }

    /// <summary>
    /// cvlc arguments for a stream. Exit when the input ends (instead of idling silently) so PlaybackEngine can
    /// reconnect, and let VLC's HTTP access module reconnect by itself first. <c>normvol</c> is VLC's running
    /// volume normalizer, the only option for a stream whose loudness can't be measured ahead of time.
    /// </summary>
    public static IReadOnlyList<string> StreamArguments(string url, string? alsaCard, bool normalize)
    {
        var arguments = new List<string> { "--play-and-exit", "--http-reconnect" };
        if (alsaCard is { } card)
        {
            arguments.Add("--aout=alsa");
            arguments.Add($"--alsa-audio-device=hw:{card}");
        }

        if (normalize)
        {
            arguments.Add("--audio-filter=normvol");
        }

        arguments.Add(url);
        return arguments;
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
