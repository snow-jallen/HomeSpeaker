using System.Runtime.InteropServices;
using HomeSpeaker.Server2.Player;
using HomeSpeaker.Server2.Services;
using HomeSpeaker.Shared;

namespace HomeSpeaker.Server2;

/// <summary>
/// The Windows dev-machine player: desktop VLC for songs and streams, the Core Audio endpoint for volume.
/// Queue, repeat, sleep timer, retries and stream reconnects live in <see cref="PlaybackEngine"/>.
/// </summary>
public class WindowsMusicPlayer : IMusicPlayer, IDisposable
{
    private readonly ILogger<WindowsMusicPlayer> logger;
    private readonly Mp3Library library;
    private readonly TimeProvider timeProvider;
    private readonly WindowsPlaybackLauncher launcher;
    private readonly PlaybackEngine engine;
    private bool disposed;

    public WindowsMusicPlayer(ILogger<WindowsMusicPlayer> logger, Mp3Library library, ILoggerFactory loggerFactory, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(loggerFactory);
        this.logger = logger;
        this.library = library;
        this.timeProvider = timeProvider;
        launcher = new WindowsPlaybackLauncher(timeProvider, loggerFactory.CreateLogger<WindowsPlaybackLauncher>());
        engine = new PlaybackEngine(
            launcher,
            timeProvider,
            loggerFactory.CreateLogger<PlaybackEngine>(),
            new IcyMetadataReader(loggerFactory.CreateLogger<IcyMetadataReader>()));
        engine.PlayerEvent += (_, message) => PlayerEvent?.Invoke(this, message);
    }

    public event EventHandler<string>? PlayerEvent;

    public PlayerStatus Status
    {
        get
        {
            var status = engine.Status;
            var (startedAt, duration) = launcher.LastSong;
            if (status.IsStream || status.CurrentSong is null || startedAt is null || duration <= TimeSpan.Zero)
            {
                return status;
            }

            // VLC prints no progress we can parse, so work out how far into the song we are.
            var elapsed = timeProvider.GetUtcNow() - startedAt.Value;
            if (elapsed < TimeSpan.Zero)
            {
                elapsed = TimeSpan.Zero;
            }

            if (elapsed > duration)
            {
                elapsed = duration;
            }

            return status with
            {
                Elapsed = elapsed,
                Remaining = duration - elapsed,
                PercentComplete = (decimal)(elapsed.TotalSeconds / duration.TotalSeconds),
            };
        }
    }

    public bool StillPlaying => engine.StillPlaying;

    public string? PlaybackProblem => engine.Problem;

    public IEnumerable<Song> SongQueue => engine.SongQueue;

    public bool RepeatMode
    {
        get => engine.RepeatMode;
        set => engine.RepeatMode = value;
    }

    public bool SleepTimerActive => engine.SleepTimerActive;

    public TimeSpan? SleepTimerRemaining => engine.SleepTimerRemaining;

    public void PlaySong(Song song) => engine.PlaySong(song);

    public void PlayStream(string streamUrl, string? name = null)
    {
        logger.LogInformation("Asked to play stream: {StreamUrl}", streamUrl);
        engine.PlayStream(streamUrl, name);
    }

    public void EnqueueSong(Song song) => engine.EnqueueSong(song);

    public void ClearQueue() => engine.ClearQueue();

    public void ResumePlay() => engine.ResumePlay();

    public void SkipToNext() => engine.SkipToNext();

    public void Stop() => engine.Stop();

    public void ShuffleQueue() => engine.ShuffleQueue();

    public void UpdateQueue(IEnumerable<string> songs) => engine.UpdateQueue(songs, library.Songs);

    public void SetSleepTimer(int minutes) => engine.SetSleepTimer(minutes);

    public void CancelSleepTimer() => engine.CancelSleepTimer();

    public static bool TryParsePlayerOutput(string output, out PlayerStatus playerStatus) =>
        LinuxSoxMusicPlayer.TryParsePlayerOutput(output, out playerStatus);

    public void SetVolume(int level0to100)
    {
        try
        {
            Audio.Volume = level0to100 / 100.0f;
        }
        catch (COMException ex) when (ex.HResult == unchecked((int)0x80070490))
        {
            logger.LogWarning("No default audio device found; cannot set volume.");
        }
    }

    public Task<int> GetVolume()
    {
        try
        {
            return Task.FromResult((int)Math.Round(Audio.Volume * 100));
        }
        catch (COMException ex) when (ex.HResult == unchecked((int)0x80070490))
        {
            logger.LogDebug("No default audio device found; returning volume as 0.");
            return Task.FromResult(0);
        }
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (!disposed)
        {
            if (disposing)
            {
                logger.LogInformation("Disposing WindowsMusicPlayer");
                engine.Dispose();
            }

            disposed = true;
        }
    }
}


[Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IAudioEndpointVolume
{
    // F(), G(), ... are unused COM method slots. Define these if you care
    int F(); int G(); int H(); int I();
    int SetMasterVolumeLevelScalar(float fLevel, Guid pguidEventContext);
    int J();
    int GetMasterVolumeLevelScalar(out float pfLevel);
    int K(); int L(); int M(); int N();
    int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, Guid pguidEventContext);
    int GetMute(out bool pbMute);
}

[Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDevice
{
    int Activate(ref Guid id, int clsCtx, int activationParams, out IAudioEndpointVolume aev);
}

[Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceEnumerator
{
    int F(); // Unused
    int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
}

[ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
internal class MMDeviceEnumeratorComObject { }

public static class Audio
{
    public static IAudioEndpointVolume Vol()
    {
        var enumerator = new MMDeviceEnumeratorComObject() as IMMDeviceEnumerator;
        if (enumerator == null)
        {
            throw new InvalidOperationException("Failed to create device enumerator");
        }

        IMMDevice? dev;
        Marshal.ThrowExceptionForHR(enumerator.GetDefaultAudioEndpoint(/*eRender*/ 0, /*eMultimedia*/ 1, out dev));

        if (dev == null)
        {
            throw new InvalidOperationException("Failed to get default audio endpoint");
        }

        IAudioEndpointVolume? epv;
        var epvid = typeof(IAudioEndpointVolume).GUID;
        Marshal.ThrowExceptionForHR(dev.Activate(ref epvid, /*CLSCTX_ALL*/ 23, 0, out epv));

        return epv ?? throw new InvalidOperationException("Failed to activate audio endpoint volume");
    }
    public static float Volume
    {
        get
        {
            Marshal.ThrowExceptionForHR(Vol().GetMasterVolumeLevelScalar(out var v));
            return v;
        }
        set { Marshal.ThrowExceptionForHR(Vol().SetMasterVolumeLevelScalar(value, Guid.Empty)); }
    }
    public static bool Mute
    {
        get
        {
            Marshal.ThrowExceptionForHR(Vol().GetMute(out var mute));
            return mute;
        }
        set { Marshal.ThrowExceptionForHR(Vol().SetMute(value, Guid.Empty)); }
    }
}
