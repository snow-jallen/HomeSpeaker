using HomeSpeaker.Server2.Player;
using HomeSpeaker.Shared;

namespace HomeSpeaker.Server2.Tests.Player;

public class PlaybackQueueTests
{
    [Fact]
    public void Dequeue_ReturnsSongsInOrder()
    {
        var queue = new PlaybackQueue();
        queue.Enqueue(song("a"));
        queue.Enqueue(song("b"));

        Assert.True(queue.TryDequeue(out var first));
        Assert.Equal("a", first.Name);
        Assert.Equal(["b"], queue.Snapshot().Select(s => s.Name));
    }

    [Fact]
    public void ReplaceWithPaths_KeepsOrderAndSkipsMissingSongs()
    {
        var queue = new PlaybackQueue();
        queue.Enqueue(song("old"));
        var library = new[] { song("a"), song("b"), song("c") };

        var missing = queue.ReplaceWithPaths(["/music/c.mp3", "/music/deleted.mp3", "/music/a.mp3"], library);

        Assert.Equal(1, missing);
        Assert.Equal(["c", "a"], queue.Snapshot().Select(s => s.Name));
    }

    [Fact]
    public void ReplaceWithPaths_DuplicatePathsInTheLibrary_DoNotThrow()
    {
        var queue = new PlaybackQueue();
        var library = new[] { song("a"), song("a") with { Name = "a again" } };

        queue.ReplaceWithPaths(["/music/a.mp3", "/music/a.mp3"], library);

        Assert.Equal(["a", "a"], queue.Snapshot().Select(s => s.Name));
    }

    [Fact]
    public void Shuffle_KeepsEverySong()
    {
        var queue = new PlaybackQueue();
        var names = Enumerable.Range(0, 50).Select(i => "s" + i).ToList();
        names.ForEach(n => queue.Enqueue(song(n)));

        queue.Shuffle(new Random(42));

        var shuffled = queue.Snapshot().Select(s => s.Name).ToList();
        Assert.Equal(names.Order(StringComparer.Ordinal), shuffled.Order(StringComparer.Ordinal));
        Assert.NotEqual(names, shuffled);
    }

    [Fact]
    public async Task ConcurrentEnqueueAndDequeue_LoseNothing()
    {
        var queue = new PlaybackQueue();
        var dequeued = 0;
        var writers = Enumerable.Range(0, 4).Select(w => Task.Run(() =>
        {
            for (var i = 0; i < 500; i++)
            {
                queue.Enqueue(song($"{w}-{i}"));
            }
        }));
        var readers = Enumerable.Range(0, 4).Select(r => Task.Run(() =>
        {
            for (var i = 0; i < 500; i++)
            {
                if (queue.TryDequeue(out _))
                {
                    Interlocked.Increment(ref dequeued);
                }
            }
        }));

        await Task.WhenAll(writers.Concat(readers));

        Assert.Equal(2000, dequeued + queue.Count);
    }

    private static Song song(string name) => new() { Name = name, Path = $"/music/{name}.mp3" };
}
