using System.Text.Json;
using HomeSpeaker.Server2.Data;
using HomeSpeaker.Server2.Services.PlayingPlaylist;
using HomeSpeaker.Server2.Tests.Photos;
using HomeSpeaker.Server2.Tests.Player;
using HomeSpeaker.Shared;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace HomeSpeaker.Server2.Tests;

public sealed class LifecycleEventsTests : IDisposable
{
    private static readonly TimeZoneInfo mountain = TimeZoneInfo.CreateCustomTimeZone("UTC-6", TimeSpan.FromHours(-6), "UTC-6", "UTC-6");
    private static readonly TimeSpan afternoon = new(15, 0, 0);

    private readonly TempDirectory mediaFolder = new();
    private readonly RecordingMusicPlayer player = new();
    private readonly PlayingPlaylistTracker tracker = new();
    private readonly List<string> libraryPaths = ["/music/current.mp3", "/music/next.mp3", "/music/other.mp3"];
    private readonly List<Mp3Library> libraries = [];

    public void Dispose()
    {
        libraries.ForEach(l => l.Dispose());
        mediaFolder.Dispose();
    }

    [Fact]
    public async Task StartAsync_DuringQuietHours_DoesNotResumeSavedPlayback()
    {
        var lifecycle = createLifecycle(localTime: new TimeSpan(22, 45, 0));
        await writeLastStateAsync(lifecycle);

        await startAndRestoreAsync(lifecycle);

        Assert.Empty(player.Played);
        Assert.Empty(player.Enqueued);
    }

    [Fact]
    public async Task StartAsync_DuringQuietHours_DiscardsSavedStateSoItCannotResumeLater()
    {
        var lifecycle = createLifecycle(localTime: new TimeSpan(3, 0, 0));
        await writeLastStateAsync(lifecycle);

        await startAndRestoreAsync(lifecycle);

        Assert.False(File.Exists(lifecycle.LastStatePath));
    }

    [Fact]
    public async Task StartAsync_OutsideQuietHours_ResumesSavedPlayback()
    {
        var lifecycle = createLifecycle(afternoon);
        await writeLastStateAsync(lifecycle);

        await startAndRestoreAsync(lifecycle);

        Assert.Equal("current", Assert.Single(player.Played).Name);
        Assert.Equal("next", Assert.Single(player.Enqueued).Name);
    }

    [Fact]
    public async Task StartAsync_DoesNotWaitForTheLibraryScan()
    {
        var release = new ManualResetEventSlim();
        var lifecycle = createLifecycle(afternoon, new BlockingTagParser(release));
        await writeLastStateAsync(lifecycle);

        var start = lifecycle.StartAsync(CancellationToken.None);

        Assert.True(start.IsCompleted);
        Assert.Empty(player.Played);
        release.Set();
        await lifecycle.Restored.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("current", Assert.Single(player.Played).Name);
    }

    [Fact]
    public async Task Resume_FindsSongsByPathNotByStaleId()
    {
        var lifecycle = createLifecycle(afternoon);
        var lastState = new LifecycleEvents.LastState
        {
            CurrentSong = new Song { SongId = 99999, Name = "stale", Path = "/music/next.mp3" },
            Queue = [new Song { SongId = 0, Name = "stale too", Path = "/music/current.mp3" }],
        };
        await File.WriteAllTextAsync(lifecycle.LastStatePath, JsonSerializer.Serialize(lastState));

        await startAndRestoreAsync(lifecycle);

        var played = Assert.Single(player.Played);
        Assert.Equal("next", played.Name);
        Assert.NotEqual(99999, played.SongId);
        Assert.Equal("current", Assert.Single(player.Enqueued).Name);
    }

    [Fact]
    public async Task Resume_SkipsSongsNoLongerInTheLibrary()
    {
        var lifecycle = createLifecycle(afternoon);
        var lastState = new LifecycleEvents.LastState
        {
            CurrentSong = new Song { Name = "deleted", Path = "/music/deleted.mp3" },
            Queue = [new Song { Name = "gone", Path = "/music/gone.mp3" }, new Song { Name = "next", Path = "/music/next.mp3" }],
        };
        await File.WriteAllTextAsync(lifecycle.LastStatePath, JsonSerializer.Serialize(lastState));

        await startAndRestoreAsync(lifecycle);

        Assert.Equal("next", Assert.Single(player.Played).Name);
        Assert.Empty(player.Enqueued);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{\"CurrentSong\": {\"Name\": ")]
    [InlineData("not json at all")]
    public async Task StartAsync_CorruptState_StartsAnywayAndMovesTheFileAside(string contents)
    {
        var lifecycle = createLifecycle(afternoon);
        await File.WriteAllTextAsync(lifecycle.LastStatePath, contents);

        await startAndRestoreAsync(lifecycle);

        Assert.Empty(player.Played);
        Assert.False(File.Exists(lifecycle.LastStatePath));
        Assert.Equal(contents, await File.ReadAllTextAsync(lifecycle.CorruptStatePath));
    }

    [Fact]
    public async Task StartAsync_NullState_StartsWithNothing()
    {
        var lifecycle = createLifecycle(afternoon);
        await File.WriteAllTextAsync(lifecycle.LastStatePath, "null");

        await startAndRestoreAsync(lifecycle);

        Assert.Empty(player.Played);
    }

    [Fact]
    public async Task Restart_RemembersWhichPlaylistWasPlaying()
    {
        var before = createLifecycle(afternoon);
        await startAndRestoreAsync(before);
        player.PlaySong(new Song { SongId = 1, Name = "current", Path = "/music/current.mp3" });
        player.EnqueueSong(new Song { SongId = 2, Name = "next", Path = "/music/next.mp3" });
        tracker.Started("Sunday", ["/music/current.mp3", "/music/next.mp3"]);
        await before.StopAsync(CancellationToken.None);
        tracker.Forget();

        var restartedPlayer = new RecordingMusicPlayer();
        var after = createLifecycle(afternoon, playerOverride: restartedPlayer);
        await startAndRestoreAsync(after);

        Assert.Equal("current", Assert.Single(restartedPlayer.Played).Name);
        Assert.Equal("Sunday", tracker.PlaylistFor(new Song { Name = "next", Path = "/music/next.mp3" }));
    }

    [Fact]
    public async Task Restart_FromAStateSavedWithoutAPlaylist_LeavesNoPlaylist()
    {
        var lifecycle = createLifecycle(afternoon);
        await writeLastStateAsync(lifecycle);

        await startAndRestoreAsync(lifecycle);

        Assert.Null(tracker.PlaylistFor(new Song { Name = "current", Path = "/music/current.mp3" }));
    }

    [Fact]
    public async Task Resume_SkippedWhenSomethingAlreadyStartedPlaying()
    {
        var lifecycle = createLifecycle(afternoon);
        await writeLastStateAsync(lifecycle);
        player.PlaySong(new Song { Name = "user pick", Path = "/music/other.mp3" });

        await startAndRestoreAsync(lifecycle);

        Assert.Equal("user pick", Assert.Single(player.Played).Name);
    }

    [Fact]
    public async Task PlaybackChange_IsSavedAfterTheDelayWithoutAShutdown()
    {
        var time = new TimerTimeProvider(atLocal(afternoon));
        var eventingPlayer = new EventingMusicPlayer();
        var lifecycle = createLifecycle(afternoon, playerOverride: eventingPlayer, time: time);
        await startAndRestoreAsync(lifecycle);

        eventingPlayer.PlaySong(new Song { Name = "current", Path = "/music/current.mp3" });
        eventingPlayer.EnqueueSong(new Song { Name = "next", Path = "/music/next.mp3" });
        time.Advance(LifecycleEvents.SaveDelay - TimeSpan.FromSeconds(1));
        Assert.False(File.Exists(lifecycle.LastStatePath));

        time.Advance(TimeSpan.FromSeconds(1));

        var saved = JsonSerializer.Deserialize<LifecycleEvents.LastState>(await File.ReadAllTextAsync(lifecycle.LastStatePath))!;
        Assert.Equal("/music/current.mp3", saved.CurrentSong?.Path);
        Assert.Equal(["/music/next.mp3"], saved.Queue!.Select(s => s.Path));
        Assert.False(File.Exists(lifecycle.LastStatePath + ".tmp"));
    }

    [Fact]
    public async Task PlaybackStopped_RemovesTheSavedState()
    {
        var time = new TimerTimeProvider(atLocal(afternoon));
        var eventingPlayer = new EventingMusicPlayer();
        var lifecycle = createLifecycle(afternoon, playerOverride: eventingPlayer, time: time);
        await startAndRestoreAsync(lifecycle);
        eventingPlayer.PlaySong(new Song { Name = "current", Path = "/music/current.mp3" });
        time.Advance(LifecycleEvents.SaveDelay);
        Assert.True(File.Exists(lifecycle.LastStatePath));

        eventingPlayer.Stop();
        time.Advance(LifecycleEvents.SaveDelay);

        Assert.False(File.Exists(lifecycle.LastStatePath));
    }

    [Fact]
    public async Task StopAsync_BeforeTheResumeHappened_KeepsTheSavedState()
    {
        var release = new ManualResetEventSlim();
        var lifecycle = createLifecycle(afternoon, new BlockingTagParser(release));
        await writeLastStateAsync(lifecycle);
        await lifecycle.StartAsync(CancellationToken.None);

        await lifecycle.StopAsync(CancellationToken.None);
        release.Set();

        Assert.True(File.Exists(lifecycle.LastStatePath));
    }

    [Fact]
    public async Task Stream_IsSavedAndResumedAsAStream()
    {
        var streamingPlayer = new EventingMusicPlayer();
        streamingPlayer.PlayStream("http://radio.example/live", "Classical");
        var saving = createLifecycle(afternoon, playerOverride: streamingPlayer);
        await startAndRestoreAsync(saving);
        await saving.StopAsync(CancellationToken.None);

        var restarted = new EventingMusicPlayer();
        await startAndRestoreAsync(createLifecycle(afternoon, playerOverride: restarted));

        Assert.Equal(("http://radio.example/live", "Classical"), restarted.LastStream);
    }

    private static DateTimeOffset atLocal(TimeSpan localTime) =>
        new DateTimeOffset(new DateTime(2026, 10, 13) + localTime, mountain.BaseUtcOffset).ToUniversalTime();

    private static async Task startAndRestoreAsync(LifecycleEvents lifecycle)
    {
        await lifecycle.StartAsync(CancellationToken.None);
        await lifecycle.Restored.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private static async Task writeLastStateAsync(LifecycleEvents lifecycle)
    {
        var lastState = new LifecycleEvents.LastState
        {
            CurrentSong = new Song { SongId = 1, Name = "Current", Path = "/music/current.mp3" },
            Queue = [new Song { SongId = 2, Name = "Next", Path = "/music/next.mp3" }]
        };
        await File.WriteAllTextAsync(lifecycle.LastStatePath, JsonSerializer.Serialize(lastState));
    }

    private LifecycleEvents createLifecycle(TimeSpan localTime, ITagParser? parser = null, IMusicPlayer? playerOverride = null, TimeProvider? time = null)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [ConfigKeys.MediaFolder] = mediaFolder.Path })
            .Build();
        var library = new Mp3Library(new ListFileSource(libraryPaths), parser ?? new NameTagParser(), new OnDiskDataStore(), NullLogger<Mp3Library>.Instance);
        libraries.Add(library);
        return new LifecycleEvents(
            NullLogger<LifecycleEvents>.Instance,
            playerOverride ?? player,
            config,
            time ?? new FixedTimeProvider(atLocal(localTime), mountain),
            tracker,
            library);
    }

    private sealed class ListFileSource(IReadOnlyList<string> paths) : IFileSource
    {
        public string RootFolder => "/music-that-does-not-exist";

        public IEnumerable<string> GetAllMp3s() => paths;

        public void SoftDelete(string path) => throw new NotSupportedException();
    }

    private sealed class NameTagParser : ITagParser
    {
        public Song CreateSong(string fullPath) => new() { Name = Path.GetFileNameWithoutExtension(fullPath), Path = fullPath };

        public void UpdateSongTags(string fullPath, string name, string artist, string album) => throw new NotSupportedException();
    }

    private sealed class BlockingTagParser(ManualResetEventSlim release) : ITagParser
    {
        public Song CreateSong(string fullPath)
        {
            release.Wait(TimeSpan.FromSeconds(10));
            return new Song { Name = Path.GetFileNameWithoutExtension(fullPath), Path = fullPath };
        }

        public void UpdateSongTags(string fullPath, string name, string artist, string album) => throw new NotSupportedException();
    }
}
