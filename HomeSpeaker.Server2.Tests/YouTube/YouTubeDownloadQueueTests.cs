using HomeSpeaker.Server2.Services;
using HomeSpeaker.Server2.Services.YouTube;
using Microsoft.Extensions.Logging.Abstractions;

namespace HomeSpeaker.Server2.Tests.YouTube;

public sealed class YouTubeDownloadQueueTests : IAsyncLifetime
{
    // Real-looking (11-character) video ids: the queue refuses anything else.
    private const string A = "aaaaaaaaaaa";
    private const string B = "bbbbbbbbbbb";
    private const string C = "ccccccccccc";

    private readonly FakeDownloader downloader = new();
    private readonly YouTubeDownloadQueue queue;

    public YouTubeDownloadQueueTests()
    {
        queue = new YouTubeDownloadQueue(downloader, NullLogger<YouTubeDownloadQueue>.Instance);
    }

    public Task InitializeAsync() => queue.StartAsync(CancellationToken.None);

    public async Task DisposeAsync()
    {
        downloader.ReleaseAll();
        await queue.StopAsync(CancellationToken.None);
        queue.Dispose();
    }

    [Fact]
    public async Task DownloadsEveryVideoInOrderOneAtATime()
    {
        queue.Enqueue([request(A), request(B), request(C)]);

        await downloader.Started(A);
        Assert.Equal([YouTubeDownloadStatus.Downloading, YouTubeDownloadStatus.Queued, YouTubeDownloadStatus.Queued], statuses());

        downloader.Finish(A);
        await downloader.Started(B);
        downloader.Finish(B, alreadyThere: true);
        await downloader.Started(C);
        downloader.Finish(C);
        await waitUntil(() => queue.Snapshot().All(d => d.IsFinished));

        Assert.Equal([YouTubeDownloadStatus.Done, YouTubeDownloadStatus.AlreadyHad, YouTubeDownloadStatus.Done], statuses());
        Assert.Equal([A, B, C], downloader.Order);
    }

    [Fact]
    public async Task AVideoAlreadyWaitingIsNotQueuedTwice()
    {
        Assert.Equal(2, queue.Enqueue([request(A), request(B)]));
        Assert.Equal(1, queue.Enqueue([request(B), request(C)]));

        Assert.Equal([A, B, C], queue.Snapshot().Select(d => d.VideoId));
        await downloader.Started(A);
    }

    [Fact]
    public async Task ASavedVideoIsNotQueuedAgain()
    {
        queue.Enqueue([request(A)]);
        await downloader.Started(A);
        downloader.Finish(A);
        await waitUntil(() => queue.Find(A)!.IsFinished);

        Assert.Equal(1, queue.Enqueue([request(A), request(B)]));
        Assert.Equal([A, B], queue.Snapshot().Select(d => d.VideoId));
    }

    [Fact]
    public async Task AFailedVideoCanBeQueuedAgain()
    {
        queue.Enqueue([request(A)]);
        await downloader.Started(A);
        downloader.Fail(A, "network down");
        await waitUntil(() => queue.Find(A)!.IsFinished);

        var failed = queue.Find(A)!;
        Assert.Equal(YouTubeDownloadStatus.Failed, failed.Status);
        Assert.Equal("network down", failed.Error);

        Assert.Equal(1, queue.Enqueue([request(A)]));
        Assert.NotSame(failed, queue.Find(A));
        Assert.Equal(2, queue.Snapshot().Count(d => d.VideoId == A));
    }

    [Fact]
    public async Task OneFailureDoesNotStopTheRest()
    {
        queue.Enqueue([request(A), request(B)]);
        await downloader.Started(A);
        downloader.Fail(A, "private video");
        await downloader.Started(B);
        downloader.Finish(B);
        await waitUntil(() => queue.Snapshot().All(d => d.IsFinished));

        Assert.Equal([YouTubeDownloadStatus.Failed, YouTubeDownloadStatus.Done], statuses());
    }

    [Fact]
    public async Task CancelAllStopsTheCurrentDownloadAndSkipsTheRest()
    {
        queue.Enqueue([request(A), request(B), request(C)]);
        await downloader.Started(A);

        queue.CancelAll();
        await waitUntil(() => queue.Snapshot().All(d => d.IsFinished));

        Assert.Equal([YouTubeDownloadStatus.Cancelled, YouTubeDownloadStatus.Cancelled, YouTubeDownloadStatus.Cancelled], statuses());
        Assert.Equal([A], downloader.Order);
    }

    [Fact]
    public async Task ClearFinishedKeepsWhatIsStillGoing()
    {
        queue.Enqueue([request(A), request(B)]);
        await downloader.Started(A);
        downloader.Finish(A);
        await downloader.Started(B);

        queue.ClearFinished();

        Assert.Equal([B], queue.Snapshot().Select(d => d.VideoId));
    }

    [Fact]
    public async Task ProgressIsReportedOnTheItem()
    {
        queue.Enqueue([request(A)]);
        await downloader.Started(A);

        downloader.Report(A, 0.42);

        Assert.Equal(0.42, queue.Find(A)!.Progress, 3);
    }

    [Fact]
    public void PlaylistRequestsShareTheTitleAndAreNumbered()
    {
        var contents = new YouTubeLinkContents("Road Trip", [video(A), video(B)]);

        var requests = YouTubeDownloads.RequestsFor(contents).ToList();

        Assert.Equal([new YouTubeDownloadRequest(A, "Song " + A, "Channel", "Road Trip", 1), new YouTubeDownloadRequest(B, "Song " + B, "Channel", "Road Trip", 2)], requests);
    }

    [Fact]
    public void ASingleVideoRequestHasNoCollection()
    {
        var requests = YouTubeDownloads.RequestsFor(new YouTubeLinkContents(null, [video(A)])).ToList();

        Assert.Equal([new YouTubeDownloadRequest(A, "Song " + A, "Channel")], requests);
    }

    [Theory]
    [InlineData("a")]
    [InlineData("../../etc/passwd")]
    [InlineData("")]
    public void ARequestWithoutAVideoIdIsRefused(string id)
    {
        var result = queue.TryEnqueue([request(id), request(A)]);

        Assert.Equal(1, result.Added);
        Assert.Equal(1, result.Invalid);
        Assert.True(result.Rejected);
        Assert.NotNull(result.Error);
        Assert.Equal([A], queue.Snapshot().Select(d => d.VideoId));
    }

    [Fact]
    public void AWatchLinkIsQueuedAsItsId()
    {
        Assert.Equal(1, queue.Enqueue([request("https://www.youtube.com/watch?v=" + A)]));
        Assert.Equal(0, queue.Enqueue([request(A)]));

        Assert.Equal([A], queue.Snapshot().Select(d => d.VideoId));
    }

    [Fact]
    public void AFullQueueRefusesMore()
    {
        var many = Enumerable.Range(0, YouTubeDownloadQueue.MaxPending + 3)
            .Select(i => request("v" + i.ToString("D10", System.Globalization.CultureInfo.InvariantCulture)))
            .ToList();

        var result = queue.TryEnqueue(many);

        Assert.Equal(YouTubeDownloadQueue.MaxPending, result.Added);
        Assert.Equal(3, result.OverCapacity);
        Assert.Contains("full", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AThrowingSubscriberDoesNotStopDownloads()
    {
        queue.Changed += () => throw new InvalidOperationException("page went away");

        queue.Enqueue([request(A), request(B)]);
        await downloader.Started(A);
        downloader.Finish(A);
        await downloader.Started(B);
        downloader.Finish(B);
        await waitUntil(() => queue.Snapshot().All(d => d.IsFinished));

        Assert.Equal([YouTubeDownloadStatus.Done, YouTubeDownloadStatus.Done], statuses());
    }

    [Fact]
    public void EnsureRoom_RefusesUnderOneGigabyte()
    {
        YoutubeService.EnsureRoom(YoutubeService.MinFreeBytes);
        Assert.Throws<IOException>(() => YoutubeService.EnsureRoom(YoutubeService.MinFreeBytes - 1));
    }

    private static YouTubeDownloadRequest request(string id) => new(id, "Song " + id, "Channel");

    private static VideoDto video(string id) => new("Song " + id, id, "https://youtu.be/" + id, null, "Channel", null);

    private List<YouTubeDownloadStatus> statuses() => queue.Snapshot().Select(d => d.Status).ToList();

    private static async Task waitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting");
            await Task.Delay(10);
        }
    }

    /// <summary>Each download waits until the test finishes, fails or cancels it.</summary>
    private sealed class FakeDownloader : IYouTubeDownloader
    {
        private readonly Dictionary<string, TaskCompletionSource<bool>> results = [];
        private readonly Dictionary<string, TaskCompletionSource> started = [];
        private readonly Dictionary<string, IProgress<double>> progress = [];
        private readonly Lock gate = new();

        public List<string> Order { get; } = [];

        public async Task<bool> DownloadAsync(YouTubeDownloadRequest request, IProgress<double> progress, CancellationToken cancellationToken)
        {
            TaskCompletionSource<bool> result;
            lock (gate)
            {
                Order.Add(request.VideoId);
                result = resultFor(request.VideoId);
                this.progress[request.VideoId] = progress;
                startedFor(request.VideoId).TrySetResult();
            }

            using var registration = cancellationToken.Register(() => result.TrySetCanceled(cancellationToken));
            return await result.Task;
        }

        public Task Started(string id)
        {
            lock (gate)
            {
                return startedFor(id).Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
        }

        public void Finish(string id, bool alreadyThere = false)
        {
            lock (gate)
            {
                resultFor(id).TrySetResult(!alreadyThere);
            }
        }

        public void Fail(string id, string message)
        {
            lock (gate)
            {
                resultFor(id).TrySetException(new InvalidOperationException(message));
            }
        }

        public void Report(string id, double value)
        {
            lock (gate)
            {
                progress[id].Report(value);
            }
        }

        public void ReleaseAll()
        {
            lock (gate)
            {
                foreach (var r in results.Values)
                {
                    r.TrySetResult(true);
                }
            }
        }

        private TaskCompletionSource<bool> resultFor(string id) =>
            results.TryGetValue(id, out var r) ? r : results[id] = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private TaskCompletionSource startedFor(string id) =>
            started.TryGetValue(id, out var s) ? s : started[id] = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
