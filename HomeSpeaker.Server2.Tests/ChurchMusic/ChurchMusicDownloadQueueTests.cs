using HomeSpeaker.Server2.Services.AlbumArt;
using HomeSpeaker.Server2.Services.ChurchMusic;
using HomeSpeaker.Server2.Tests.Photos;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace HomeSpeaker.Server2.Tests.ChurchMusic;

public sealed class ChurchMusicDownloadQueueTests : IDisposable
{
    private static readonly ChurchMusicCollection collection = new("peaceful-moments", "Peaceful Moments", "Playlists", new Uri("https://www.churchofjesuschrist.org/imgs/c/full/400,/0/default"));

    private readonly TempDirectory media = new();
    private readonly FakeCatalog catalog = new();
    private readonly FakeDownloader downloader = new();
    private readonly FakePlaylists playlists = new();

    public void Dispose() => media.Dispose();

    private static ChurchMusicTrack track(string slug, params string[] kinds) =>
        new(slug, "Title " + slug, null, kinds.Select(k => new ChurchMusicAudio(k, new Uri($"https://assets.churchofjesuschrist.org/{slug}.mp3"), TimeSpan.Zero)).ToList());

    private ChurchMusicDownloadQueue createQueue() => new(
        catalog,
        downloader,
        playlists,
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [ConfigKeys.MediaFolder] = media.Path }).Build(),
        NullLogger<ChurchMusicDownloadQueue>.Instance);

    private static async Task<ChurchMusicDownload> runAsync(ChurchMusicDownloadQueue queue, ChurchMusicVersion version = ChurchMusicVersion.Singing)
    {
        Assert.Null(queue.Enqueue(collection, version));
        await queue.StartAsync(CancellationToken.None);
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (!queue.Snapshot().All(d => d.IsFinished))
            {
                Assert.True(DateTime.UtcNow < deadline, "The download didn't finish.");
                await Task.Delay(10);
            }

            return queue.Snapshot().Single();
        }
        finally
        {
            await queue.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task Download_SavesEachSongInOrder_SkipsWhatItHas_AndFillsThePlaylist()
    {
        catalog.Tracks = [track("one", "AUDIO_VOCAL"), track("two", "AUDIO_VOCAL"), track("sheet-only"), track("three", "AUDIO_VOCAL_CONGREGATION")];
        var folder = ChurchMusicNames.Folder(media.Path, "Peaceful Moments");
        Directory.CreateDirectory(folder);
        await File.WriteAllBytesAsync(Path.Combine(folder, "two.mp3"), []);
        using var queue = createQueue();

        var download = await runAsync(queue);

        Assert.Equal(ChurchMusicDownloadStatus.Done, download.Status);
        Assert.Equal((4, 2, 1, 1, 0), (download.Total, download.Saved, download.AlreadyHad, download.Unavailable, download.Failed));
        Assert.Equal(["one", "three"], downloader.Saved.Select(r => r.Track.Slug));
        Assert.Equal([1, 4], downloader.Saved.Select(r => r.TrackNumber));
        Assert.All(downloader.Saved, r => Assert.Equal("Peaceful Moments", r.Album));
        Assert.Equal(1, downloader.CoverRequests);
        Assert.Equal("Peaceful Moments", playlists.Name);
        Assert.Equal(["one.mp3", "two.mp3", "three.mp3"], playlists.Paths.Select(Path.GetFileName));
        Assert.All(playlists.Paths, p => Assert.Equal(folder, Path.GetDirectoryName(p)));
    }

    [Fact]
    public async Task Accompaniment_GoesToItsOwnPlaylistAndFolder()
    {
        catalog.Tracks = [track("one", "AUDIO_VOCAL", "AUDIO_ACCOMPANIMENT")];
        using var queue = createQueue();

        var download = await runAsync(queue, ChurchMusicVersion.Accompaniment);

        Assert.Equal("Peaceful Moments (Accompaniment)", download.PlaylistName);
        Assert.Equal("AUDIO_ACCOMPANIMENT", Assert.Single(downloader.Saved).Audio.Kind);
        Assert.Equal(ChurchMusicNames.Folder(media.Path, "Peaceful Moments (Accompaniment)"), Path.GetDirectoryName(downloader.Saved[0].DestinationPath));
        Assert.Equal("Peaceful Moments (Accompaniment)", playlists.Name);
    }

    [Fact]
    public async Task ASongThatFails_IsCounted_AndTheRestStillSave()
    {
        catalog.Tracks = [track("one", "AUDIO_VOCAL"), track("bad", "AUDIO_VOCAL"), track("three", "AUDIO_VOCAL")];
        downloader.FailSlug = "bad";
        using var queue = createQueue();

        var download = await runAsync(queue);

        Assert.Equal(ChurchMusicDownloadStatus.Done, download.Status);
        Assert.Equal((2, 1), (download.Saved, download.Failed));
        Assert.Contains("Title bad", download.Error, StringComparison.Ordinal);
        Assert.Equal(["one.mp3", "three.mp3"], playlists.Paths.Select(Path.GetFileName));
    }

    [Fact]
    public async Task SongListThatCantBeRead_Fails_WithoutTouchingThePlaylist()
    {
        catalog.Error = new HttpRequestException("offline");
        using var queue = createQueue();

        var download = await runAsync(queue);

        Assert.Equal(ChurchMusicDownloadStatus.Failed, download.Status);
        Assert.Equal("offline", download.Error);
        Assert.Null(playlists.Name);
    }

    [Fact]
    public void Enqueue_SameCollectionTwice_IsRefused_ButTheOtherVersionIsNot()
    {
        using var queue = createQueue();

        Assert.Null(queue.Enqueue(collection, ChurchMusicVersion.Singing));
        Assert.NotNull(queue.Enqueue(collection, ChurchMusicVersion.Singing));
        Assert.Null(queue.Enqueue(collection, ChurchMusicVersion.Accompaniment));
        Assert.NotNull(queue.FindActive(collection.Slug, ChurchMusicVersion.Singing));
    }

    [Fact]
    public void Enqueue_PastTheLimit_IsRefused()
    {
        using var queue = createQueue();
        for (var i = 0; i < ChurchMusicDownloadQueue.MaxPending; i++)
        {
            Assert.Null(queue.Enqueue(collection with { Slug = $"c{i}" }, ChurchMusicVersion.Singing));
        }

        Assert.NotNull(queue.Enqueue(collection with { Slug = "one-more" }, ChurchMusicVersion.Singing));
    }

    [Fact]
    public async Task Cancel_KeepsWhatWasSaved_OnThePlaylist()
    {
        catalog.Tracks = [track("one", "AUDIO_VOCAL"), track("slow", "AUDIO_VOCAL"), track("three", "AUDIO_VOCAL")];
        downloader.BlockSlug = "slow";
        using var queue = createQueue();
        Assert.Null(queue.Enqueue(collection, ChurchMusicVersion.Singing));
        await queue.StartAsync(CancellationToken.None);
        try
        {
            await downloader.Blocked.Task.WaitAsync(TimeSpan.FromSeconds(10));
            queue.Cancel(queue.Snapshot().Single());
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (!queue.Snapshot().Single().IsFinished)
            {
                Assert.True(DateTime.UtcNow < deadline, "The download didn't stop.");
                await Task.Delay(10);
            }
        }
        finally
        {
            await queue.StopAsync(CancellationToken.None);
        }

        var download = queue.Snapshot().Single();
        Assert.Equal(ChurchMusicDownloadStatus.Cancelled, download.Status);
        Assert.Equal(["one.mp3"], playlists.Paths.Select(Path.GetFileName));
    }

    private sealed class FakeCatalog : IChurchMusicCatalog
    {
        public IReadOnlyList<ChurchMusicTrack> Tracks { get; set; } = [];

        public Exception? Error { get; set; }

        public Task<IReadOnlyList<ChurchMusicCollection>> GetCollectionsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ChurchMusicCollection>>([collection]);

        public Task<IReadOnlyList<ChurchMusicTrack>> GetTracksAsync(string slug, CancellationToken cancellationToken) =>
            Error is { } error ? Task.FromException<IReadOnlyList<ChurchMusicTrack>>(error) : Task.FromResult(Tracks);
    }

    private sealed class FakeDownloader : IChurchMusicTrackDownloader
    {
        public List<ChurchMusicSaveRequest> Saved { get; } = [];

        public int CoverRequests { get; private set; }

        public string? FailSlug { get; set; }

        public string? BlockSlug { get; set; }

        public TaskCompletionSource Blocked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<AlbumArtImage?> GetCoverAsync(Uri? url, CancellationToken cancellationToken)
        {
            CoverRequests++;
            return Task.FromResult<AlbumArtImage?>(null);
        }

        public async Task SaveAsync(ChurchMusicSaveRequest request, CancellationToken cancellationToken)
        {
            if (request.Track.Slug == FailSlug)
            {
                throw new IOException("403 Forbidden");
            }

            if (request.Track.Slug == BlockSlug)
            {
                Blocked.TrySetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(request.DestinationPath)!);
            await File.WriteAllBytesAsync(request.DestinationPath, [], cancellationToken);
            Saved.Add(request);
        }
    }

    private sealed class FakePlaylists : IChurchMusicPlaylists
    {
        public string? Name { get; private set; }

        public List<string> Paths { get; } = [];

        public Task AddMissingAsync(string playlistName, IReadOnlyList<string> songPaths, CancellationToken cancellationToken)
        {
            Name = playlistName;
            Paths.AddRange(songPaths);
            return Task.CompletedTask;
        }
    }
}
