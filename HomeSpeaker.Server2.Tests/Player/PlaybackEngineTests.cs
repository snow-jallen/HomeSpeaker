using HomeSpeaker.Server2.Player;
using HomeSpeaker.Shared;
using Microsoft.Extensions.Logging.Abstractions;

namespace HomeSpeaker.Server2.Tests.Player;

public sealed class PlaybackEngineTests : IDisposable
{
    private const string StreamUrl = "http://radio.example/stream";

    private readonly TimerTimeProvider time = new();
    private readonly FakeLauncher launcher = new();
    private readonly PlaybackEngine engine;
    private readonly List<string> events = [];

    public PlaybackEngineTests()
    {
        engine = new PlaybackEngine(launcher, time, NullLogger.Instance);
        engine.PlayerEvent += (_, message) => events.Add(message);
    }

    public void Dispose() => engine.Dispose();

    [Fact]
    public void SongEndingNaturally_PlaysTheNextQueuedSong()
    {
        engine.PlaySong(song("a"));
        engine.EnqueueSong(song("b"));

        time.Advance(TimeSpan.FromMinutes(3));
        launcher.Last.Exit(0);

        Assert.Equal(["/music/a.mp3", "/music/b.mp3"], launcher.Started.Select(p => p.Target));
        Assert.Equal("b", engine.Status.CurrentSong?.Name);
        Assert.Empty(engine.SongQueue);
    }

    [Fact]
    public void SkipWhileTheSongEndsByItself_AdvancesOnce()
    {
        engine.PlaySong(song("a"));
        engine.EnqueueSong(song("b"));
        engine.EnqueueSong(song("c"));
        var first = launcher.Last;
        time.Advance(TimeSpan.FromMinutes(3));

        engine.SkipToNext();

        // The exit of the song that was skipped arrives late; it must not skip "b" too.
        first.Exit(0);

        Assert.Equal(["/music/a.mp3", "/music/b.mp3"], launcher.Started.Select(p => p.Target));
        Assert.Equal("b", engine.Status.CurrentSong?.Name);
        Assert.Equal(["c"], engine.SongQueue.Select(s => s.Name));
        Assert.True(first.Killed);
    }

    [Fact]
    public void ExitOfAReplacedProcess_IsIgnored()
    {
        engine.PlaySong(song("a"));
        engine.EnqueueSong(song("queued"));
        var first = launcher.Last;

        engine.PlaySong(song("b"));
        first.Exit(137);

        Assert.Equal("b", engine.Status.CurrentSong?.Name);
        Assert.Equal(["queued"], engine.SongQueue.Select(s => s.Name));
    }

    [Fact]
    public void ProgressFromAReplacedProcess_IsIgnored()
    {
        engine.PlaySong(song("a"));
        var first = launcher.Last;
        engine.PlaySong(song("b"));

        first.Report(new PlayerStatus { Elapsed = TimeSpan.FromMinutes(2), StillPlaying = true });

        Assert.Equal(TimeSpan.Zero, engine.Status.Elapsed);
        launcher.Last.Report(new PlayerStatus { Elapsed = TimeSpan.FromSeconds(5), StillPlaying = true });
        Assert.Equal(TimeSpan.FromSeconds(5), engine.Status.Elapsed);
    }

    [Fact]
    public void QueueEnds_StatusIsEmpty()
    {
        engine.PlaySong(song("a"));
        time.Advance(TimeSpan.FromMinutes(3));
        launcher.Last.Exit(0);

        Assert.False(engine.StillPlaying);
        Assert.Null(engine.Status.CurrentSong);
        Assert.Contains("Queue finished", events);
    }

    [Fact]
    public void EnqueueWhileStopped_PlaysAtOnce()
    {
        engine.EnqueueSong(song("a"));

        Assert.Equal("a", engine.Status.CurrentSong?.Name);
        Assert.True(engine.StillPlaying);
        Assert.Contains("Playing a", events);
    }

    [Fact]
    public void AudioDeviceGone_StopsConsumingTheQueueAfterThreeFastFailures()
    {
        engine.PlaySong(song("a"));
        foreach (var name in new[] { "b", "c", "d", "e" })
        {
            engine.EnqueueSong(song(name));
        }

        // Each process dies at once (no time passes).
        launcher.Last.Exit(1);
        launcher.Last.Exit(1);
        launcher.Last.Exit(1);

        Assert.Equal(3, launcher.Started.Count);
        Assert.Equal(["d", "e"], engine.SongQueue.Select(s => s.Name));
        Assert.True(engine.StillPlaying);
        Assert.NotNull(engine.Problem);
        Assert.Contains(events, e => e.StartsWith(PlaybackEngine.ProblemPrefix, StringComparison.Ordinal));

        // Nothing more happens until the backoff runs out, then the same song is tried again.
        time.Advance(TimeSpan.FromSeconds(4));
        Assert.Equal(3, launcher.Started.Count);
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(4, launcher.Started.Count);
        Assert.Equal("/music/c.mp3", launcher.Last.Target);
        Assert.Equal(["d", "e"], engine.SongQueue.Select(s => s.Name));
    }

    [Fact]
    public void AudioDeviceGone_RetriesWithGrowingBackoffCappedAtAMinute()
    {
        engine.RepeatMode = true;
        engine.PlaySong(song("a"));
        for (var i = 0; i < 3; i++)
        {
            launcher.Last.Exit(1);
        }

        var expected = new[] { 5, 10, 20, 40, 60, 60 };
        foreach (var seconds in expected)
        {
            var before = launcher.Started.Count;
            time.Advance(TimeSpan.FromSeconds(seconds) - TimeSpan.FromMilliseconds(1));
            Assert.Equal(before, launcher.Started.Count);
            time.Advance(TimeSpan.FromMilliseconds(1));
            Assert.Equal(before + 1, launcher.Started.Count);
            launcher.Last.Exit(1);
        }
    }

    [Fact]
    public void AudioDeviceBack_ClearsTheProblemAndCarriesOnWithTheQueue()
    {
        engine.PlaySong(song("a"));
        engine.EnqueueSong(song("b"));
        engine.EnqueueSong(song("c"));
        engine.EnqueueSong(song("d"));
        launcher.Last.Exit(1);
        launcher.Last.Exit(1);
        launcher.Last.Exit(1);
        time.Advance(TimeSpan.FromSeconds(5));

        // This retry keeps playing.
        time.Advance(PlaybackEngine.FastFailWindow);
        Assert.Null(engine.Problem);
        Assert.Contains("Playback recovered", events);

        time.Advance(TimeSpan.FromMinutes(3));
        launcher.Last.Exit(0);
        Assert.Equal("d", engine.Status.CurrentSong?.Name);

        // The failure count was reset: a single bad file is skipped again, not held.
        engine.EnqueueSong(song("e"));
        launcher.Last.Exit(1);
        Assert.Equal("e", engine.Status.CurrentSong?.Name);
    }

    [Fact]
    public void PlayerBinaryMissing_DoesNotDrainTheQueue()
    {
        launcher.StartFailure = new System.ComponentModel.Win32Exception("No such file or directory");
        engine.EnqueueSong(song("a"));
        foreach (var name in new[] { "b", "c", "d" })
        {
            engine.EnqueueSong(song(name));
        }

        Assert.Equal(3, launcher.StartAttempts);
        Assert.Equal(["d"], engine.SongQueue.Select(s => s.Name));
        Assert.NotNull(engine.Problem);
    }

    [Fact]
    public void Stop_CancelsAPendingRetry()
    {
        engine.PlaySong(song("a"));
        launcher.Last.Exit(1);
        engine.PlaySong(song("a"));
        launcher.Last.Exit(1);
        engine.PlaySong(song("a"));
        launcher.Last.Exit(1);

        engine.Stop();
        time.Advance(TimeSpan.FromMinutes(5));

        Assert.Equal(3, launcher.Started.Count);
        Assert.False(engine.StillPlaying);
        Assert.Null(engine.Problem);
    }

    [Fact]
    public void StreamDrops_ReconnectsWithBackoff()
    {
        engine.PlayStream(StreamUrl, "Classical");
        launcher.Last.Exit(0);

        Assert.True(engine.StillPlaying);
        Assert.Equal("Classical", engine.Status.StreamName);
        Assert.Single(launcher.Started);

        time.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(2, launcher.Started.Count);
        Assert.True(launcher.Last.IsStream);

        launcher.Last.Exit(0);
        time.Advance(TimeSpan.FromSeconds(4));
        Assert.Equal(2, launcher.Started.Count);
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(3, launcher.Started.Count);
    }

    [Fact]
    public void StreamStableAgain_ResetsTheBackoff()
    {
        engine.PlayStream(StreamUrl, "Classical");
        launcher.Last.Exit(0);
        time.Advance(TimeSpan.FromSeconds(2));
        launcher.Last.Exit(0);
        time.Advance(TimeSpan.FromSeconds(5));

        time.Advance(PlaybackEngine.StreamStableAfter);
        Assert.Null(engine.Problem);
        launcher.Last.Exit(0);
        time.Advance(TimeSpan.FromSeconds(2));

        Assert.Equal(4, launcher.Started.Count);
    }

    [Fact]
    public void StreamDownForHalfAnHour_GivesUp()
    {
        engine.PlayStream(StreamUrl, "Classical");
        var attempts = 0;
        while (engine.StillPlaying && attempts < 100)
        {
            // Every reconnect fails at once.
            var started = launcher.Started.Count;
            launcher.Last.Exit(0);
            for (var s = 0; s < 61 && engine.StillPlaying && launcher.Started.Count == started; s++)
            {
                time.Advance(TimeSpan.FromSeconds(1));
            }

            attempts++;
        }

        Assert.False(engine.StillPlaying);
        Assert.Null(engine.Status.CurrentSong);
        Assert.Contains("Stream lost: Classical", events);
        Assert.InRange(attempts, 25, 40);
    }

    [Fact]
    public void StopOrNewSong_CancelsAStreamReconnect()
    {
        engine.PlayStream(StreamUrl, "Classical");
        launcher.Last.Exit(0);
        engine.Stop();
        time.Advance(TimeSpan.FromMinutes(1));
        Assert.Single(launcher.Started);

        engine.PlayStream(StreamUrl, "Classical");
        launcher.Last.Exit(0);
        engine.PlaySong(song("a"));
        time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal("/music/a.mp3", launcher.Last.Target);
        Assert.False(engine.Status.IsStream);
        Assert.Null(engine.Problem);
    }

    [Fact]
    public void ResumeAfterStoppingAStream_PlaysTheStreamAgain()
    {
        engine.PlayStream(StreamUrl, "Classical");
        engine.Stop();

        engine.ResumePlay();

        Assert.True(launcher.Last.IsStream);
        Assert.Equal("Classical", engine.Status.StreamName);
    }

    [Fact]
    public void ResumeAfterStoppingASong_PlaysThatSongAgain()
    {
        engine.PlaySong(song("a"));
        engine.EnqueueSong(song("b"));
        engine.Stop();

        engine.ResumePlay();

        Assert.Equal("a", engine.Status.CurrentSong?.Name);
        Assert.Equal(["b"], engine.SongQueue.Select(s => s.Name));
    }

    [Fact]
    public void RepeatMode_ReplaysTheLastSongWhenTheQueueIsEmpty()
    {
        engine.RepeatMode = true;
        engine.PlaySong(song("a"));
        time.Advance(TimeSpan.FromMinutes(3));
        launcher.Last.Exit(0);

        Assert.Equal(2, launcher.Started.Count);
        Assert.Equal("a", engine.Status.CurrentSong?.Name);
    }

    [Fact]
    public void SleepTimer_StopsPlaybackAndClearsTheQueue()
    {
        engine.PlaySong(song("a"));
        engine.EnqueueSong(song("b"));
        engine.SetSleepTimer(30);

        time.Advance(TimeSpan.FromMinutes(30));

        Assert.False(engine.StillPlaying);
        Assert.Empty(engine.SongQueue);
        Assert.False(engine.SleepTimerActive);
        Assert.Contains("Sleep timer: stopped", events);
    }

    [Fact]
    public void UpdateQueue_SkipsSongsNoLongerInTheLibrary()
    {
        var library = new[] { song("a"), song("b") };

        engine.UpdateQueue(["/music/b.mp3", "/music/gone.mp3", "/music/a.mp3"], library);

        Assert.Equal(["b", "a"], engine.SongQueue.Select(s => s.Name));
    }

    [Fact]
    public void ConcurrentSkipsAndExits_NeverRunTwoProcessesAtOnce()
    {
        for (var i = 0; i < 50; i++)
        {
            engine.EnqueueSong(song("s" + i));
        }

        var processes = launcher.Started;
        Parallel.For(0, 200, i =>
        {
            if (i % 2 == 0)
            {
                engine.SkipToNext();
            }
            else
            {
                FakeProcess? current;
                lock (processes)
                {
                    current = processes.Count > 0 ? processes[^1] : null;
                }

                current?.Exit(0);
            }
        });

        // Every process but the current one was killed or reported its own exit; at most one is live.
        Assert.True(launcher.Started.Count(p => !p.Killed && !p.Disposed) <= 1);
    }

    private static Song song(string name) => new() { Name = name, Path = $"/music/{name}.mp3" };
}
