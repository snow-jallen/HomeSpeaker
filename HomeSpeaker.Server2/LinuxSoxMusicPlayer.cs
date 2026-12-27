using CliWrap.Buffered;
using HomeSpeaker.Server2.Player;
using HomeSpeaker.Server2.Services;
using HomeSpeaker.Server2.Services.Loudness;
using HomeSpeaker.Shared;

namespace HomeSpeaker.Server2;

/// <summary>
/// The Raspberry Pi player: songs through sox <c>play</c>, streams through <c>cvlc</c>, volume through
/// <c>amixer</c>. Queue, repeat, sleep timer, retries and stream reconnects live in <see cref="PlaybackEngine"/>.
/// </summary>
public class LinuxSoxMusicPlayer : IMusicPlayer, IDisposable
{
    /// <summary>How long a volume read is reused before <c>amixer</c> runs again.</summary>
    public static readonly TimeSpan VolumeMaxAge = TimeSpan.FromSeconds(2);

    /// <summary>The audio device is re-detected at most this often while <c>amixer</c> keeps failing.</summary>
    public static readonly TimeSpan RedetectInterval = TimeSpan.FromMinutes(1);

    // The speaker is inaudible below ~40% on the ALSA mixer, so slider values
    // 1-100 map onto the usable 40-100 ALSA range. Slider 0 is true silence
    // (ALSA 0%) rather than the floor, so dragging to zero actually mutes
    // instead of leaving the speaker playing at 40%. Raw levels between 1 and
    // 39 - reachable only from outside the app, e.g. the physical volume knob -
    // read back as slider 1 (quiet-but-audible, distinct from mute); the old
    // behavior clamped that whole band to slider 0, so dragging a UI slider
    // showing "0" would jump the hardware back up to the floor.
    private const int VolumeFloor = 40;
    private const int AmixerFailuresBeforeRedetect = 3;
    private const int DefaultVolume = 50;

    private readonly ILogger<LinuxSoxMusicPlayer> logger;
    private readonly Mp3Library library;
    private readonly AudioDeviceDetector audioDeviceDetector;
    private readonly TimeProvider timeProvider;
    private readonly PlaybackEngine engine;
    private readonly VolumeCache volumeCache;
    private volatile bool deviceDetectionComplete;
    private bool disposed;

    // Volume set/get coordination. amixer only offers ~1% granularity over the
    // 40-100 usable range, so the 0-100 slider can't be losslessly round-tripped
    // through ALSA for every value (61 raw steps can't represent 101 slider
    // positions). Caching the slider value we last successfully wrote lets
    // GetVolume() return that exact value back when the hardware still reads the
    // same raw level, instead of a quantization-rounded neighbor - which is what
    // made the UI slider visibly "snap" a step within a couple seconds of being
    // dragged. When the raw level no longer matches (e.g. the physical volume
    // knob was turned), we fall through to recomputing from the raw reading so
    // real external changes still show up.
    private readonly SemaphoreSlim volumeSetLock = new(1, 1);
    private readonly Lock volumeMappingLock = new();
    private int volumeRequestVersion;
    private int appliedVolumeVersion;
    private int lastRequestedSliderLevel = -1;
    private int? lastSetActualLevel;
    private int? lastSetSliderLevel;
    private int consecutiveAmixerFailures;
    private int redetectInProgress;
    private long lastRedetectUtcTicks;

    public LinuxSoxMusicPlayer(ILogger<LinuxSoxMusicPlayer> logger, Mp3Library library, ILoggerFactory loggerFactory, AudioDeviceDetector audioDeviceDetector, TimeProvider timeProvider, IVolumeLeveler leveler)
    {
        ArgumentNullException.ThrowIfNull(loggerFactory);
        this.logger = logger;
        this.library = library;
        this.audioDeviceDetector = audioDeviceDetector;
        this.timeProvider = timeProvider;
        engine = new PlaybackEngine(
            new LinuxPlaybackLauncher(audioDeviceDetector, loggerFactory.CreateLogger<LinuxPlaybackLauncher>(), leveler),
            timeProvider,
            loggerFactory.CreateLogger<PlaybackEngine>(),
            new IcyMetadataReader(loggerFactory.CreateLogger<IcyMetadataReader>()));
        engine.PlayerEvent += (_, message) => PlayerEvent?.Invoke(this, message);
        volumeCache = new VolumeCache(timeProvider, VolumeMaxAge, readHardwareVolumeAsync);

        // Start device detection in background
        _ = initializeAudioDeviceAsync();
    }

    public event EventHandler<string>? PlayerEvent;

    public PlayerStatus Status => engine.Status;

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

    public void PlayStream(string streamUrl, string? name = null)
    {
        logger.LogInformation("Asked to play stream: {StreamUrl}", streamUrl);
        engine.PlayStream(streamUrl, name);
    }

    public void PlaySong(Song song) => engine.PlaySong(song);

    public void EnqueueSong(Song song) => engine.EnqueueSong(song);

    public void ClearQueue() => engine.ClearQueue();

    public void ResumePlay() => engine.ResumePlay();

    public void SkipToNext() => engine.SkipToNext();

    public void Stop() => engine.Stop();

    public void ShuffleQueue() => engine.ShuffleQueue();

    public void UpdateQueue(IEnumerable<string> songs) => engine.UpdateQueue(songs, library.Songs);

    public void SetSleepTimer(int minutes) => engine.SetSleepTimer(minutes);

    public void CancelSleepTimer() => engine.CancelSleepTimer();

    public static bool TryParsePlayerOutput(string output, out PlayerStatus playerStatus)
    {
        try
        {
            var parts = output.Split(IMusicPlayer.Separators, StringSplitOptions.RemoveEmptyEntries);
            var percentComplete = decimal.Parse(parts[0].Substring(parts[0].IndexOf(':') + 1)) / 100;
            var elapsedTime = TimeSpan.Parse(parts[1]);
            var remainingTime = TimeSpan.Parse(parts[2]);
            playerStatus = new PlayerStatus
            {
                Elapsed = elapsedTime,
                PercentComplete = percentComplete,
                Remaining = remainingTime,
                StillPlaying = true
            };
            return true;
        }
        catch
        {
            playerStatus = new PlayerStatus();
            return false;
        }
    }

    /// <summary>
    /// The volume clients see. Reads come from a cache refreshed at most every <see cref="VolumeMaxAge"/>
    /// (one amixer at a time), so status pollers don't each spawn a process.
    /// </summary>
    public async Task<int> GetVolume()
    {
        // While a SetVolume is still in flight, report the level that was just
        // requested instead of the soon-to-be-stale hardware reading.
        var requested = Volatile.Read(ref lastRequestedSliderLevel);
        if (requested >= 0 && Volatile.Read(ref appliedVolumeVersion) != Volatile.Read(ref volumeRequestVersion))
        {
            return requested;
        }

        return await volumeCache.GetAsync() ?? DefaultVolume;
    }

    public void SetVolume(int level0to100)
    {
        var slider = Math.Clamp(level0to100, 0, 100);
        Volatile.Write(ref lastRequestedSliderLevel, slider);
        volumeCache.Set(slider);
        var myVersion = Interlocked.Increment(ref volumeRequestVersion);
        _ = setVolumeAsync(slider, myVersion);
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    internal static int SliderToActual(int slider0to100)
    {
        var slider = Math.Max(0, Math.Min(100, slider0to100));
        if (slider == 0)
        {
            return 0;
        }

        return (int)Math.Round(VolumeFloor + (100 - VolumeFloor) * ((slider - 1) / 99.0));
    }

    internal static int ActualToSlider(int actual0to100)
    {
        var actual = Math.Max(0, Math.Min(100, actual0to100));
        if (actual == 0)
        {
            return 0;
        }

        if (actual < VolumeFloor)
        {
            return 1;
        }

        return (int)Math.Round(1 + (actual - VolumeFloor) * 99.0 / (100 - VolumeFloor));
    }

    protected virtual void Dispose(bool disposing)
    {
        if (!disposed)
        {
            if (disposing)
            {
                logger.LogInformation("Disposing LinuxSoxMusicPlayer");
                engine.Dispose();
                volumeSetLock.Dispose();
            }

            disposed = true;
        }
    }

    private async Task initializeAudioDeviceAsync()
    {
        try
        {
            await audioDeviceDetector.DetectAndSelectDeviceAsync();
            logger.LogInformation("Audio device initialization complete. Using card: {Card}, mixer: {Mixer}",
                audioDeviceDetector.SelectedCard ?? "(default)",
                audioDeviceDetector.SelectedMixerControl ?? "(default)");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to initialize audio device, will use system defaults");
        }
        finally
        {
            deviceDetectionComplete = true;
        }
    }

    private async Task ensureDeviceDetectedAsync()
    {
        // Wait up to 5 seconds for device detection to complete
        var timeout = timeProvider.GetUtcNow().AddSeconds(5);
        while (!deviceDetectionComplete && timeProvider.GetUtcNow() < timeout)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), timeProvider, CancellationToken.None);
        }
    }

    // VolumeCache calls this at most once per VolumeMaxAge; null means "couldn't read, keep the last value".
    private async Task<int?> readHardwareVolumeAsync()
    {
        await ensureDeviceDetectedAsync();

        var card = audioDeviceDetector.SelectedCard ?? "0";
        var mixer = audioDeviceDetector.SelectedMixerControl ?? "PCM";

        try
        {
            var result = await CliWrap.Cli.Wrap("amixer")
                                 .WithArguments(["-c", card, "sget", mixer])
                                 .WithValidation(CliWrap.CommandResultValidation.None)
                                 .ExecuteBufferedAsync(CancellationToken.None);

            if (result.ExitCode != 0)
            {
                await noteAmixerFailureAsync("sget", card, mixer, $"exit code {result.ExitCode}: {result.StandardError.Trim()}", exception: null);
                return null;
            }

            var actual = tryParseAmixerLevel(result.StandardOutput);
            if (!actual.HasValue)
            {
                return null;
            }

            noteAmixerSuccess();
            lock (volumeMappingLock)
            {
                // If the raw ALSA level still matches what we last wrote, hand back the
                // exact slider value we set rather than re-deriving it - the 40-100 raw
                // range can't represent all 101 slider positions, so re-deriving would
                // sometimes land one step off and make the UI slider jitter on its own.
                // If the raw level has moved (e.g. someone turned the physical knob),
                // fall through and recompute so the real change is reflected.
                if (lastSetActualLevel.HasValue && lastSetSliderLevel.HasValue && actual.Value == lastSetActualLevel.Value)
                {
                    return lastSetSliderLevel.Value;
                }

                var slider = ActualToSlider(actual.Value);
                lastSetActualLevel = actual.Value;
                lastSetSliderLevel = slider;
                return slider;
            }
        }
        catch (Exception ex)
        {
            await noteAmixerFailureAsync("sget", card, mixer, ex.Message, ex);
            return null;
        }
    }

    private async Task setVolumeAsync(int slider, int myVersion)
    {
        try
        {
            await ensureDeviceDetectedAsync();

            await volumeSetLock.WaitAsync(CancellationToken.None);
            try
            {
                // A newer SetVolume call already arrived while we were waiting our turn
                // (e.g. the user dragged the slider several times in a row) - only the
                // most recent request should actually reach amixer.
                if (myVersion != Volatile.Read(ref volumeRequestVersion))
                {
                    return;
                }

                var card = audioDeviceDetector.SelectedCard ?? "0";
                var mixer = audioDeviceDetector.SelectedMixerControl ?? "PCM";
                var actualLevel = SliderToActual(slider);

                logger.LogInformation("Setting volume on card {Card} mixer {Mixer}: {Slider}% (slider) -> {Actual}% (amixer)",
                    card, mixer, slider, actualLevel);

                try
                {
                    var result = await CliWrap.Cli.Wrap("amixer")
                                         .WithArguments(["-c", card, "sset", mixer, $"{actualLevel}%"])
                                         .WithValidation(CliWrap.CommandResultValidation.None)
                                         .ExecuteBufferedAsync(CancellationToken.None);

                    if (result.ExitCode == 0)
                    {
                        noteAmixerSuccess();

                        // amixer sset echoes the resulting mixer state. Cache the raw
                        // level the hardware actually accepted - USB DACs quantize to
                        // their own dB steps, so it isn't always the value we asked
                        // for, and caching the request would make the next GetVolume
                        // miss the cache and re-derive a one-off slider value.
                        var accepted = tryParseAmixerLevel(result.StandardOutput) ?? actualLevel;
                        lock (volumeMappingLock)
                        {
                            lastSetActualLevel = accepted;
                            lastSetSliderLevel = slider;
                        }

                        volumeCache.Set(slider);
                    }
                    else
                    {
                        await noteAmixerFailureAsync("sset", card, mixer, $"exit code {result.ExitCode}: {result.StandardError.Trim()}", exception: null);
                    }
                }
                catch (Exception ex)
                {
                    await noteAmixerFailureAsync("sset", card, mixer, ex.Message, ex);
                }
            }
            finally
            {
                volumeSetLock.Release();
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Unexpected failure applying volume request {Version}", myVersion);
        }
        finally
        {
            // This request is no longer in flight no matter how it ended - GetVolume
            // must go back to trusting hardware reads. Advance-only so a superseded
            // request finishing late can't re-latch past a newer, already-applied one.
            advanceAppliedVolumeVersion(myVersion);
        }
    }

    private void advanceAppliedVolumeVersion(int version)
    {
        while (true)
        {
            var current = Volatile.Read(ref appliedVolumeVersion);
            if (version <= current || Interlocked.CompareExchange(ref appliedVolumeVersion, version, current) == current)
            {
                return;
            }
        }
    }

    private static int? tryParseAmixerLevel(string amixerOutput)
    {
        var lines = amixerOutput.Split(Environment.NewLine);
        var volumeLine = lines.FirstOrDefault(l => l.Contains("Mono:"))
                      ?? lines.FirstOrDefault(l => l.Contains("Front Left:"))
                      ?? lines.FirstOrDefault(l => l.Contains('%'));

        return volumeLine?
            .Split('[', ']', '%')
            .Skip(1)
            .Select(p => int.TryParse(p, out var v) ? v : -1)
            .Where(v => v >= 0)
            .Cast<int?>()
            .FirstOrDefault();
    }

    private void noteAmixerSuccess()
    {
        if (Interlocked.Exchange(ref consecutiveAmixerFailures, 0) > 0)
        {
            logger.LogInformation("amixer is working again on card {Card}", audioDeviceDetector.SelectedCard);
        }
    }

    // amixer failures usually mean the card we auto-detected at startup no longer
    // exists - most commonly because the USB speaker was unplugged/replugged (or
    // reset by its hub) and ALSA renumbered the cards. Re-running detection lets
    // us recover without requiring a restart. Only the first failure of a streak is
    // a warning, and detection runs at most once per RedetectInterval, so an
    // unplugged speaker doesn't flood the log or spawn aplay every few seconds.
    private async Task noteAmixerFailureAsync(string command, string card, string mixer, string detail, Exception? exception)
    {
        var failures = Interlocked.Increment(ref consecutiveAmixerFailures);
        if (failures == 1)
        {
            logger.LogWarning(exception, "amixer {Command} failed for card {Card} mixer {Mixer}: {Detail}", command, card, mixer, detail);
        }
        else
        {
            logger.LogDebug("amixer {Command} still failing for card {Card} mixer {Mixer} ({Failures} in a row): {Detail}", command, card, mixer, failures, detail);
        }

        if (failures < AmixerFailuresBeforeRedetect)
        {
            return;
        }

        var now = timeProvider.GetUtcNow().UtcTicks;
        if (now - Interlocked.Read(ref lastRedetectUtcTicks) < RedetectInterval.Ticks)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref redetectInProgress, 1, 0) != 0)
        {
            return;
        }

        try
        {
            Interlocked.Exchange(ref lastRedetectUtcTicks, now);
            var previousCard = audioDeviceDetector.SelectedCard;
            var previousMixer = audioDeviceDetector.SelectedMixerControl;
            await audioDeviceDetector.DetectAndSelectDeviceAsync();

            // Keep the last known volume for the UI (no jump to 50); just stop trusting the raw-level
            // mapping, which belonged to the old card.
            lock (volumeMappingLock)
            {
                lastSetActualLevel = null;
            }

            if (previousCard != audioDeviceDetector.SelectedCard || previousMixer != audioDeviceDetector.SelectedMixerControl)
            {
                logger.LogInformation("Re-detected audio device after repeated amixer failures: card={Card} mixer={Mixer}",
                    audioDeviceDetector.SelectedCard, audioDeviceDetector.SelectedMixerControl);
            }
            else
            {
                logger.LogDebug("Re-ran audio device detection; still card={Card} mixer={Mixer}",
                    audioDeviceDetector.SelectedCard, audioDeviceDetector.SelectedMixerControl);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to re-detect audio device after repeated amixer failures");
        }
        finally
        {
            Volatile.Write(ref redetectInProgress, 0);
        }
    }
}
