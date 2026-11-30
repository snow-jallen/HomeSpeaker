using HomeSpeaker.Server2.Data;
using HomeSpeaker.Server2.Tests.AlbumArt;
using HomeSpeaker.Server2.Tests.Photos;
using HomeSpeaker.Shared;
using Microsoft.Extensions.Logging.Abstractions;

namespace HomeSpeaker.Server2.Tests;

public class Mp3LibraryTests
{
    private const int FileCount = 20;

    [Fact]
    public async Task Songs_ManyConcurrentReadersWhileDirty_RescanOnce()
    {
        var parser = new SlowTagParser(TimeSpan.FromMilliseconds(5));
        using var library = createLibrary(parser);
        _ = library.Songs.Count();
        parser.Reset();

        library.MarkDirty("test");
        var readers = Enumerable.Range(0, 16).Select(_ => Task.Run(() => library.Songs.Count())).ToArray();
        await Task.WhenAll(readers);

        // One rescan of every file, not one per reader that queued behind the first.
        Assert.Equal(FileCount, parser.ParseCount);
        Assert.False(library.IsDirty);
    }

    [Fact]
    public async Task Songs_ReadDuringRescan_SeesCompleteLibrary()
    {
        var parser = new SlowTagParser(TimeSpan.FromMilliseconds(5));
        using var library = createLibrary(parser);
        _ = library.Songs.Count();

        library.MarkDirty("test");
        var rescan = Task.Run(() => library.Songs.Count());
        var counts = new List<int>();
        while (!rescan.IsCompleted)
        {
            counts.Add(library.Songs.Count(s => s is not null));
            await Task.Delay(1);
        }

        await rescan;
        Assert.All(counts, count => Assert.Equal(FileCount, count));
    }

    [Fact]
    public void Songs_MarkedDirtyDuringRescan_RescansAgainOnNextRead()
    {
        var parser = new SlowTagParser(TimeSpan.Zero);
        using var library = createLibrary(parser);
        _ = library.Songs.Count();
        parser.Reset();

        // A change that lands mid-rescan must not be lost when that rescan finishes.
        parser.OnParse = count =>
        {
            if (count == 1)
            {
                library.MarkDirty("change during rescan");
            }
        };
        library.MarkDirty("test");
        _ = library.Songs.Count();
        Assert.True(library.IsDirty);

        parser.OnParse = null;
        _ = library.Songs.Count();
        Assert.False(library.IsDirty);

        // Files without a stamp (this fake has none) are read on every rescan.
        Assert.Equal(FileCount * 2, parser.ParseCount);
    }

    [Fact]
    public void SyncHistory_RecordsReasonAndCounts()
    {
        var parser = new SlowTagParser(TimeSpan.Zero) { FailPath = "/music/song-3.mp3" };
        using var library = createLibrary(parser);
        _ = library.Songs.Count();

        library.MarkDirty("youtube-cached");
        _ = library.Songs.Count();

        var last = library.SyncHistory[^1];
        Assert.Equal("youtube-cached", last.Reason);
        Assert.Equal(FileCount, last.Files);
        Assert.Equal(1, last.Failures);
        Assert.Equal("startup", library.SyncHistory[0].Reason);
    }

    [Fact]
    public void Construction_DoesNotScan()
    {
        var parser = new SlowTagParser(TimeSpan.Zero);
        using var library = createLibrary(parser);

        Assert.Equal(0, parser.ParseCount);
        Assert.False(library.IsLoaded);
    }

    [Fact]
    public async Task StartLoading_ScansInTheBackgroundAndReadsMeanwhileAreEmpty()
    {
        var release = new ManualResetEventSlim();
        var parser = new SlowTagParser(TimeSpan.Zero) { OnParse = _ => release.Wait(TimeSpan.FromSeconds(10)) };
        using var library = createLibrary(parser);

        var ready = library.StartLoading();

        Assert.Empty(library.Songs);
        Assert.False(library.IsLoaded);

        release.Set();
        await ready.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(library.IsLoaded);
        Assert.Equal(FileCount, library.Songs.Count());
    }

    [Fact]
    public async Task StartLoading_RaisesLibraryChangedWhenDone()
    {
        using var library = createLibrary(new SlowTagParser(TimeSpan.Zero));
        var changed = new TaskCompletionSource();
        library.LibraryChanged += (_, _) => changed.TrySetResult();

        await library.StartLoading().WaitAsync(TimeSpan.FromSeconds(10));

        await changed.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void Rescan_ReadsOnlyNewAndChangedFiles()
    {
        var files = new StampedFileSource();
        files.Set("/music/a.mp3", 100);
        files.Set("/music/b.mp3", 200);
        var parser = new SlowTagParser(TimeSpan.Zero);
        using var library = new Mp3Library(files, parser, new OnDiskDataStore(), NullLogger<Mp3Library>.Instance);
        _ = library.Songs.Count();
        parser.Reset();

        files.Set("/music/b.mp3", 250);
        files.Set("/music/c.mp3", 300);
        library.MarkDirty("test");

        Assert.Equal(3, library.Songs.Count());
        Assert.Equal(["/music/b.mp3", "/music/c.mp3"], parser.Parsed.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Rescan_RemovesDeletedFilesAndRemembersUnreadableOnes()
    {
        var files = new StampedFileSource();
        files.Set("/music/a.mp3", 100);
        files.Set("/music/broken.mp3", 100);
        var parser = new SlowTagParser(TimeSpan.Zero) { FailPath = "/music/broken.mp3" };
        using var library = new Mp3Library(files, parser, new OnDiskDataStore(), NullLogger<Mp3Library>.Instance);
        _ = library.Songs.Count();
        parser.Reset();

        files.Remove("/music/a.mp3");
        library.MarkDirty("test");

        Assert.Empty(library.Songs);
        Assert.Equal(0, parser.ParseCount);
        Assert.Equal(1, library.SyncHistory[^1].Failures);
    }

    [Fact]
    public void SongIds_StayTheSameWhenFilesAreAdded()
    {
        var files = new StampedFileSource();
        files.Set("/music/m.mp3", 1);
        files.Set("/music/z.mp3", 1);
        using var library = new Mp3Library(files, new SlowTagParser(TimeSpan.Zero), new OnDiskDataStore(), NullLogger<Mp3Library>.Instance);
        var before = library.Songs.ToDictionary(s => s.Path!, s => s.SongId);

        // Sorts first, so a list position would have renumbered everything.
        files.Set("/music/a.mp3", 1);
        library.MarkDirty("youtube-cached");
        var after = library.Songs.ToDictionary(s => s.Path!, s => s.SongId);

        Assert.Equal(before["/music/m.mp3"], after["/music/m.mp3"]);
        Assert.Equal(before["/music/z.mp3"], after["/music/z.mp3"]);
    }

    [Fact]
    public void SongIds_SurviveARestart()
    {
        var files = new StampedFileSource();
        files.Set("/music/a.mp3", 1);
        files.Set("/music/b.mp3", 1);
        using var first = new Mp3Library(files, new SlowTagParser(TimeSpan.Zero), new OnDiskDataStore(), NullLogger<Mp3Library>.Instance);
        using var second = new Mp3Library(files, new SlowTagParser(TimeSpan.Zero), new OnDiskDataStore(), NullLogger<Mp3Library>.Instance);

        Assert.Equal(
            first.Songs.OrderBy(s => s.Path, StringComparer.Ordinal).Select(s => s.SongId),
            second.Songs.OrderBy(s => s.Path, StringComparer.Ordinal).Select(s => s.SongId));
    }

    [Theory]
    [InlineData("/music/Album/song.mp3", false, true)]
    [InlineData("/music/Album/SONG.MP3", false, true)]
    [InlineData("/music/New Album", true, true)]
    [InlineData("/music/HomeSpeaker.db-wal", false, false)]
    [InlineData("/music/lastState.json.tmp", false, false)]
    [InlineData("/music/YouTube Cache/video.mp3.part", false, false)]
    [InlineData("/music/.photo-cache/abc.jpg", false, false)]
    [InlineData("/music/.photo-cache/videos", true, false)]
    [InlineData("/music/.keys/key.xml", false, false)]
    [InlineData("/music/.hidden/song.mp3", false, false)]
    [InlineData("/elsewhere/song.mp3", false, false)]
    public void IsRelevantChange_OnlyMp3sAndFoldersOutsideDotFolders(string path, bool isDirectory, bool expected) =>
        Assert.Equal(expected, Mp3Library.IsRelevantChange("/music", path, isDirectory));

    [Fact]
    public async Task Watcher_NoticesAnAlbumFolderMovedIn()
    {
        using var media = new TempDirectory();
        using var staging = new TempDirectory();
        var album = Directory.CreateDirectory(Path.Combine(staging.Path, "Album")).FullName;
        TestMp3.Create(album, "one.mp3", "One", "Artist", "Album");
        using var library = new Mp3Library(new DefaultFileSource(media.Path), new DefaultTagParser(NullLogger<DefaultTagParser>.Instance), new OnDiskDataStore(), NullLogger<Mp3Library>.Instance);
        await library.StartLoading().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(library.Songs);
        var changed = new TaskCompletionSource();
        library.LibraryChanged += (_, _) => changed.TrySetResult();

        // mv raises only a folder event, no per-file ones.
        Directory.Move(album, Path.Combine(media.Path, "Album"));

        await changed.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal("One", Assert.Single(library.Songs).Name);
    }

    private static Mp3Library createLibrary(ITagParser parser) =>
        new(new FakeFileSource(), parser, new OnDiskDataStore(), NullLogger<Mp3Library>.Instance);

    private sealed class FakeFileSource : IFileSource
    {
        // A folder that doesn't exist, so the library skips its filesystem watcher.
        public string RootFolder => Path.Combine(Path.GetTempPath(), "homespeaker-missing-" + Guid.NewGuid().ToString("N"));

        public IEnumerable<string> GetAllMp3s() => Enumerable.Range(0, FileCount).Select(i => $"/music/song-{i}.mp3").ToList();

        public void SoftDelete(string path) => throw new NotSupportedException();
    }

    private sealed class StampedFileSource : IFileSource
    {
        private static readonly DateTime written = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private readonly Dictionary<string, FileStamp> files = new(StringComparer.Ordinal);

        public string RootFolder => "/music-that-does-not-exist";

        public void Set(string path, long size) => files[path] = new FileStamp(size, written);

        public void Remove(string path) => files.Remove(path);

        public IEnumerable<string> GetAllMp3s() => files.Keys.ToList();

        public FileStamp? GetStamp(string path) => files.TryGetValue(path, out var stamp) ? stamp : null;

        public void SoftDelete(string path) => throw new NotSupportedException();
    }

    private sealed class SlowTagParser(TimeSpan delay) : ITagParser
    {
        private int parseCount;

        public int ParseCount => Volatile.Read(ref parseCount);

        public List<string> Parsed { get; } = [];

        public string? FailPath { get; init; }

        public Action<int>? OnParse { get; set; }

        public void Reset()
        {
            Interlocked.Exchange(ref parseCount, 0);
            lock (Parsed)
            {
                Parsed.Clear();
            }
        }

        public Song CreateSong(string fullPath)
        {
            var count = Interlocked.Increment(ref parseCount);
            lock (Parsed)
            {
                Parsed.Add(fullPath);
            }

            OnParse?.Invoke(count);
            if (delay > TimeSpan.Zero)
            {
                Thread.Sleep(delay);
            }

            if (fullPath == FailPath)
            {
                throw new InvalidOperationException("Unable to find MP3 tags for " + fullPath);
            }

            return new Song { Name = Path.GetFileNameWithoutExtension(fullPath), Path = fullPath };
        }

        public void UpdateSongTags(string fullPath, string name, string artist, string album) => throw new NotSupportedException();
    }
}
