using HomeSpeaker.Server2.Services.Photos;
using System.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace HomeSpeaker.Server2.Tests.Photos;

public sealed class PhotoSyncerTests : IDisposable
{
    private const string IdA = "11111111-1111-4111-8111-111111111111";
    private const string IdB = "22222222-2222-4222-8222-222222222222";
    private readonly TempDirectory temp = new();
    private readonly FakeImmichClient immich = new();
    private readonly PhotoCacheStore store;
    private readonly PhotoLibrary library;

    public PhotoSyncerTests()
    {
        store = new PhotoCacheStore(temp.Path, NullLogger<PhotoCacheStore>.Instance);
        library = new PhotoLibrary(store, new FixedTimeProvider(new DateTimeOffset(2026, 10, 13, 12, 0, 0, TimeSpan.Zero)), new Random(1));
    }

    public void Dispose() => temp.Dispose();

    private PhotoSyncer createSyncer(ILogger<PhotoSyncer>? logger = null, int cacheSize = 40, int rotatePercent = 25)
    {
        var options = Options.Create(new ImmichOptions { BaseUrl = "https://immich.test", ApiKey = "key", AlbumId = "album", CacheSize = cacheSize, RotatePercent = rotatePercent });
        return new(
            new ImmichPhotoSource(immich, options),
            store,
            library,
            options,
            logger ?? NullLogger<PhotoSyncer>.Instance,
            new Random(42));
    }

    [Fact]
    public async Task Sync_FolderSource_CachesPhotosAndLibraryCountsThem()
    {
        using var photos = new TempDirectory();
        for (var i = 0; i < 3; i++)
        {
            File.WriteAllBytes(Path.Combine(photos.Path, $"p{i}.jpg"), TestJpeg.Header(8, 6));
        }

        var syncer = new PhotoSyncer(
            new FolderPhotoSource(photos.Path),
            store,
            library,
            Options.Create(new ImmichOptions()),
            NullLogger<PhotoSyncer>.Instance,
            new Random(42));

        Assert.True(await syncer.SyncAsync(CancellationToken.None));

        Assert.Equal(3, store.ListCachedImageIds().Count());
        Assert.Equal(3, library.Count);
    }

    private static string idFor(int n) => new Guid(n, 0, 0, new byte[8]).ToString();

    private void addImages(int count)
    {
        for (var i = 1; i <= count; i++)
        {
            immich.Assets.Add(asset(idFor(i)));
        }
    }

    private int cachedFileCount() => Directory.GetFiles(temp.Path, "*.jpg").Length;

    private static ImmichAsset asset(string id, string? city = "Bear Lake") => new(id, new DateTime(2021, 8, 14), city, "Utah", null);

    private static ImmichAsset videoAsset(string id, int durationMs, string? city = "Bear Lake") =>
        new(id, new DateTime(2021, 8, 14), city, "Utah", null, IsVideo: true, DurationMs: durationMs);

    [Fact]
    public async Task Sync_VideoIsRecordedButNeverDownloadedOrFaceChecked()
    {
        immich.Assets.AddRange([asset(IdA), videoAsset(IdB, 12345)]);

        Assert.True(await createSyncer().SyncAsync(CancellationToken.None));

        Assert.Equal([IdA], immich.Downloaded);
        Assert.Equal([IdA], immich.FacesRequested);
        Assert.False(store.HasImage(IdB));
        var video = Assert.Single(store.LoadManifest(), p => string.Equals(p.AssetId, IdB, StringComparison.Ordinal));
        Assert.True(video.IsVideo);
        Assert.Equal(12345, video.DurationMs);
        Assert.Equal(0, video.ImageWidth);
        Assert.Empty(video.Faces);
        Assert.Equal(2, library.Count);
    }

    [Fact]
    public async Task Sync_ExistingVideoIsKeptAndMetadataRefreshed()
    {
        immich.Assets.Add(videoAsset(IdB, 1000));
        await createSyncer().SyncAsync(CancellationToken.None);

        immich.Assets[0] = videoAsset(IdB, 2000, city: "Garden City");
        await createSyncer().SyncAsync(CancellationToken.None);

        var video = Assert.Single(store.LoadManifest());
        Assert.Equal(2000, video.DurationMs);
        Assert.Equal("Garden City", video.City);
        Assert.True(video.IsVideo);
        Assert.Empty(immich.Downloaded);
    }

    [Fact]
    public async Task Sync_RemovesVideoThatLeftTheAlbum()
    {
        immich.Assets.AddRange([asset(IdA), videoAsset(IdB, 1000)]);
        await createSyncer().SyncAsync(CancellationToken.None);

        immich.Assets.RemoveAll(a => string.Equals(a.Id, IdB, StringComparison.Ordinal));
        await createSyncer().SyncAsync(CancellationToken.None);

        Assert.Equal([IdA], store.LoadManifest().Select(p => p.AssetId));
        Assert.False(library.IsVideo(IdB));
    }

    [Fact]
    public async Task Sync_DownloadsNewAssets_AndNormalizesFaces()
    {
        immich.Assets.Add(asset(IdA));
        immich.Faces[IdA] = [new ImmichFace(100, 50, 300, 250, 1000, 500)];

        Assert.True(await createSyncer().SyncAsync(CancellationToken.None));

        var entry = Assert.Single(store.LoadManifest());
        Assert.True(store.HasImage(IdA));
        Assert.Equal(1000, entry.ImageWidth);
        Assert.Equal(500, entry.ImageHeight);
        Assert.Equal(new FaceBox(0.1, 0.1, 0.3, 0.5), Assert.Single(entry.Faces));
        Assert.Equal(1, library.Count);
    }

    [Fact]
    public async Task Sync_RemovesAssetsNoLongerInAlbum()
    {
        immich.Assets.AddRange([asset(IdA), asset(IdB)]);
        await createSyncer().SyncAsync(CancellationToken.None);

        immich.Assets.RemoveAll(a => string.Equals(a.Id, IdB, StringComparison.Ordinal));
        await createSyncer().SyncAsync(CancellationToken.None);

        Assert.Equal([IdA], store.LoadManifest().Select(p => p.AssetId));
        Assert.False(store.HasImage(IdB));
        Assert.Equal(1, library.Count);
    }

    [Fact]
    public async Task Sync_DoesNotRedownloadCachedAssets_ButRefreshesMetadata()
    {
        immich.Assets.Add(asset(IdA));
        await createSyncer().SyncAsync(CancellationToken.None);
        immich.Downloaded.Clear();

        immich.Assets[0] = asset(IdA, city: "Garden City");
        await createSyncer().SyncAsync(CancellationToken.None);

        Assert.Empty(immich.Downloaded);
        Assert.Equal("Garden City", Assert.Single(store.LoadManifest()).City);
    }

    [Fact]
    public async Task Sync_WhenAlbumFetchFails_KeepsExistingCache()
    {
        immich.Assets.Add(asset(IdA));
        await createSyncer().SyncAsync(CancellationToken.None);

        immich.AlbumError = new HttpRequestException("401 Unauthorized");
        Assert.False(await createSyncer().SyncAsync(CancellationToken.None));

        Assert.Equal([IdA], store.LoadManifest().Select(p => p.AssetId));
        Assert.True(store.HasImage(IdA));
    }

    [Fact]
    public async Task Sync_SkipsAssetWhoseDownloadFails()
    {
        immich.Assets.AddRange([asset(IdA), asset(IdB)]);
        immich.FailingDownloads.Add(IdB);

        Assert.True(await createSyncer().SyncAsync(CancellationToken.None));

        Assert.Equal([IdA, IdB], store.LoadManifest().Select(p => p.AssetId).Order(StringComparer.Ordinal));
        Assert.True(store.HasImage(IdA));
        Assert.False(store.HasImage(IdB));
        Assert.Equal(1, library.Count);
        Assert.Empty(Directory.GetFiles(temp.Path, "*.tmp"));
    }

    [Fact]
    public async Task Sync_SkipsAssetWhoseDownloadTimesOut_AndStillSavesTheRest()
    {
        immich.Assets.AddRange([asset(IdA), asset(IdB)]);
        immich.TimedOutDownloads.Add(IdA);

        Assert.True(await createSyncer().SyncAsync(CancellationToken.None));

        Assert.Equal([IdA, IdB], store.LoadManifest().Select(p => p.AssetId).Order(StringComparer.Ordinal));
        Assert.False(store.HasImage(IdA));
        Assert.True(store.HasImage(IdB));
        Assert.Equal(1, library.Count);
        Assert.Empty(Directory.GetFiles(temp.Path, "*.tmp"));
    }

    [Fact]
    public async Task Sync_WhenAlbumEmptied_RemovesEverything()
    {
        immich.Assets.Add(asset(IdA));
        await createSyncer().SyncAsync(CancellationToken.None);

        immich.Assets.Clear();
        await createSyncer().SyncAsync(CancellationToken.None);

        Assert.Empty(store.LoadManifest());
        Assert.Null(library.Next());
    }

    [Fact]
    public async Task Sync_LogsHttpStatusWhenAssetDownloadFails()
    {
        immich.Assets.Add(asset(IdA));
        immich.FailingDownloads.Add(IdA);
        immich.DownloadError = new HttpRequestException("x", null, HttpStatusCode.Forbidden);
        var logger = new CapturingLogger<PhotoSyncer>();

        Assert.True(await createSyncer(logger).SyncAsync(CancellationToken.None));

        var warning = Assert.Single(logger.Entries, e => e.Level == LogLevel.Warning);
        Assert.Contains(IdA, warning.Message, StringComparison.Ordinal);
        Assert.Contains("HTTP Forbidden", warning.Message, StringComparison.Ordinal);
        Assert.Same(immich.DownloadError, warning.Exception);
    }

    [Fact]
    public async Task Sync_LogsAssetWithoutStatusWhenFailureIsNotHttp()
    {
        immich.Assets.Add(asset(IdA));
        immich.FailingDownloads.Add(IdA);
        var logger = new CapturingLogger<PhotoSyncer>();

        await createSyncer(logger).SyncAsync(CancellationToken.None);

        var warning = Assert.Single(logger.Entries, e => e.Level == LogLevel.Warning);
        Assert.Contains(IdA, warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("HTTP", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sync_LogsHttpStatusWhenAlbumFetchFails()
    {
        immich.AlbumError = new HttpRequestException("x", null, HttpStatusCode.Unauthorized);
        var logger = new CapturingLogger<PhotoSyncer>();

        Assert.False(await createSyncer(logger).SyncAsync(CancellationToken.None));

        var warning = Assert.Single(logger.Entries, e => e.Level == LogLevel.Warning);
        Assert.Contains("HTTP Unauthorized", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sync_FillsOnlyUpToCacheSize_ButIndexesWholeAlbum()
    {
        addImages(100);

        Assert.True(await createSyncer(cacheSize: 10).SyncAsync(CancellationToken.None));

        Assert.Equal(10, cachedFileCount());
        Assert.Equal(10, immich.Downloaded.Count);
        Assert.Equal(100, store.LoadManifest().Count);
        Assert.Equal(10, library.Count);
    }

    [Fact]
    public async Task Sync_TrimsOversizedCacheDownToCacheSize()
    {
        for (var i = 1; i <= 30; i++)
        {
            await store.SaveImageAsync(idFor(i), s => s.WriteAsync(new byte[] { 0xFF, 0xD8 }).AsTask());
        }

        addImages(100);

        Assert.True(await createSyncer(cacheSize: 10).SyncAsync(CancellationToken.None));

        Assert.Equal(10, cachedFileCount());
        Assert.Empty(immich.Downloaded);
        Assert.Equal(10, library.Count);
    }

    [Fact]
    public async Task Sync_RotatesConfiguredPercentOfFullCache()
    {
        addImages(100);
        await createSyncer(cacheSize: 10, rotatePercent: 30).SyncAsync(CancellationToken.None);
        var before = immich.Downloaded.ToHashSet(StringComparer.Ordinal);
        immich.Downloaded.Clear();

        await createSyncer(cacheSize: 10, rotatePercent: 30).SyncAsync(CancellationToken.None);

        Assert.Equal(3, immich.Downloaded.Count);
        Assert.DoesNotContain(immich.Downloaded, before.Contains);
        Assert.Equal(10, cachedFileCount());
        Assert.Equal(7, Directory.GetFiles(temp.Path, "*.jpg").Count(f => before.Contains(Path.GetFileNameWithoutExtension(f))));
        Assert.Equal(10, library.Count);
    }

    [Fact]
    public async Task Sync_RotatedPhotosStayServable_UntilTheLibraryStopsOfferingThem()
    {
        addImages(100);
        await createSyncer(cacheSize: 10, rotatePercent: 30).SyncAsync(CancellationToken.None);

        var offeredWithoutFile = 0;
        void drawSlides()
        {
            for (var i = 0; i < 30; i++)
            {
                if (library.Next() is { } next && (!store.HasImage(next.Id) || (next.Partner is { } partner && !store.HasImage(partner.Id))))
                {
                    offeredWithoutFile++;
                }
            }
        }

        // Downloads take minutes on a Pi; the slideshow keeps asking for slides meanwhile.
        immich.BeforeDownload = _ => drawSlides();
        await createSyncer(cacheSize: 10, rotatePercent: 30).SyncAsync(CancellationToken.None);
        immich.BeforeDownload = null;
        drawSlides();

        Assert.Equal(0, offeredWithoutFile);
        Assert.Equal(10, cachedFileCount());
        Assert.Equal(10, library.Count);
    }

    [Fact]
    public async Task Sync_UnchangedAlbum_DoesNotRewriteTheManifest()
    {
        addImages(3);
        await createSyncer().SyncAsync(CancellationToken.None);
        var manifest = Path.Combine(temp.Path, "manifest.json");
        var marked = File.GetLastWriteTimeUtc(manifest).AddHours(-1);
        File.SetLastWriteTimeUtc(manifest, marked);

        await createSyncer().SyncAsync(CancellationToken.None);
        Assert.Equal(marked, File.GetLastWriteTimeUtc(manifest));

        immich.Assets.Add(asset(IdA));
        await createSyncer().SyncAsync(CancellationToken.None);
        Assert.NotEqual(marked, File.GetLastWriteTimeUtc(manifest));
        Assert.Contains(store.LoadManifest(), p => string.Equals(p.AssetId, IdA, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sync_RotatesAtLeastOnePhoto_WhenPercentRoundsToZero()
    {
        addImages(100);
        await createSyncer(cacheSize: 10, rotatePercent: 5).SyncAsync(CancellationToken.None);
        immich.Downloaded.Clear();

        await createSyncer(cacheSize: 10, rotatePercent: 5).SyncAsync(CancellationToken.None);

        Assert.Single(immich.Downloaded);
        Assert.Equal(10, cachedFileCount());
    }

    [Fact]
    public async Task Sync_DoesNotRotate_WhenRotatePercentIsZero()
    {
        addImages(100);
        await createSyncer(cacheSize: 10, rotatePercent: 0).SyncAsync(CancellationToken.None);
        immich.Downloaded.Clear();

        await createSyncer(cacheSize: 10, rotatePercent: 0).SyncAsync(CancellationToken.None);

        Assert.Empty(immich.Downloaded);
        Assert.Equal(10, cachedFileCount());
    }

    [Fact]
    public async Task Sync_SmallAlbum_CachesEverythingAndNeverRotates()
    {
        addImages(5);
        await createSyncer(cacheSize: 10).SyncAsync(CancellationToken.None);
        Assert.Equal(5, cachedFileCount());
        immich.Downloaded.Clear();

        await createSyncer(cacheSize: 10).SyncAsync(CancellationToken.None);

        Assert.Empty(immich.Downloaded);
        Assert.Equal(5, cachedFileCount());
        Assert.Equal(5, library.Count);
    }

    [Fact]
    public async Task Sync_AlbumBarelyLargerThanCache_DoesNotRotateMoreThanItCanReplace()
    {
        addImages(11);
        await createSyncer(cacheSize: 10, rotatePercent: 50).SyncAsync(CancellationToken.None);
        immich.Downloaded.Clear();

        // Needs 5 evictions but only 1 album image is uncached, so rotation is skipped.
        await createSyncer(cacheSize: 10, rotatePercent: 50).SyncAsync(CancellationToken.None);

        Assert.Empty(immich.Downloaded);
        Assert.Equal(10, cachedFileCount());
    }

    [Fact]
    public async Task Sync_StopsAfterTwiceCacheSizeFailedDownloads()
    {
        addImages(100);
        foreach (var a in immich.Assets)
        {
            immich.FailingDownloads.Add(a.Id);
        }

        Assert.True(await createSyncer(cacheSize: 10).SyncAsync(CancellationToken.None));

        Assert.Equal(20, immich.DownloadAttempts.Count);
        Assert.Equal(20, immich.DownloadAttempts.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(0, cachedFileCount());
        Assert.Equal(100, store.LoadManifest().Count);
    }

    [Fact]
    public async Task Sync_FailedDownloadIsReplacedByAnotherAsset()
    {
        addImages(20);
        immich.FailingDownloads.Add(idFor(1));
        immich.FailingDownloads.Add(idFor(2));

        await createSyncer(cacheSize: 10).SyncAsync(CancellationToken.None);

        Assert.Equal(10, cachedFileCount());
    }

    [Fact]
    public async Task Sync_WhenAlbumFetchFails_EvictsNothingEvenIfOverfull()
    {
        addImages(30);
        await createSyncer(cacheSize: 30).SyncAsync(CancellationToken.None);

        immich.AlbumError = new HttpRequestException("boom");
        Assert.False(await createSyncer(cacheSize: 10).SyncAsync(CancellationToken.None));

        Assert.Equal(30, cachedFileCount());
        Assert.Equal(30, store.LoadManifest().Count);
    }

    [Fact]
    public async Task Sync_VideosAreIndexedButDoNotCountTowardCacheSize()
    {
        addImages(20);
        immich.Assets.AddRange(Enumerable.Range(101, 5).Select(i => videoAsset(idFor(i), 1000)));

        await createSyncer(cacheSize: 10).SyncAsync(CancellationToken.None);

        Assert.Equal(10, cachedFileCount());
        Assert.Equal(10, immich.Downloaded.Count);
        Assert.Equal(25, store.LoadManifest().Count);
        Assert.Equal(5, store.LoadManifest().Count(p => p.IsVideo));

        // 10 cached photos + round(10 * 5 videos / 20 images) = 3 sampled videos.
        Assert.Equal(13, library.Count);
    }

    [Fact]
    public async Task Sync_KeepsFaceDataOfUncachedPhoto_AndRefreshesItsMetadata()
    {
        immich.Assets.Add(asset(IdA));
        immich.Faces[IdA] = [new ImmichFace(100, 50, 300, 250, 1000, 500)];
        await createSyncer().SyncAsync(CancellationToken.None);
        store.DeleteImage(IdA);

        immich.Assets[0] = asset(IdA, city: "Garden City");
        immich.Assets.Add(asset(IdB));
        await createSyncer(cacheSize: 1, rotatePercent: 0).SyncAsync(CancellationToken.None);

        var entry = Assert.Single(store.LoadManifest(), p => string.Equals(p.AssetId, IdA, StringComparison.Ordinal));
        Assert.Equal("Garden City", entry.City);
        Assert.Equal(1000, entry.ImageWidth);
        Assert.Single(entry.Faces);
    }

    [Fact]
    public async Task Sync_LogsSummaryOnce()
    {
        addImages(20);
        immich.Assets.Add(videoAsset(idFor(500), 1000));
        var logger = new CapturingLogger<PhotoSyncer>();

        await createSyncer(logger, cacheSize: 10).SyncAsync(CancellationToken.None);

        var info = Assert.Single(logger.Entries, e => e.Level == LogLevel.Information);
        Assert.Equal("Photo sync complete: 21 album items, 10 photos cached (10 added, 0 evicted), 1 videos", info.Message);
    }

    private async Task writeOrphanAsync(int n) =>
        await store.SaveImageAsync(idFor(n), s => s.WriteAsync(new byte[] { 0xFF, 0xD8 }).AsTask());

    [Fact]
    public async Task Sync_DeletesOrphanFilesNotInManifestAndNotInAlbum()
    {
        for (var i = 1; i <= 5; i++)
        {
            await writeOrphanAsync(900 + i);
        }

        addImages(3);

        Assert.True(await createSyncer(cacheSize: 10).SyncAsync(CancellationToken.None));

        Assert.Equal(3, cachedFileCount());
        Assert.False(store.HasImage(idFor(901)));
    }

    [Fact]
    public async Task Sync_OrphanFilesInAlbumCountTowardCacheSizeAndAreTrimmed()
    {
        for (var i = 1; i <= 50; i++)
        {
            await writeOrphanAsync(i);
        }

        addImages(100);
        Assert.Empty(store.LoadManifest());

        Assert.True(await createSyncer(cacheSize: 10).SyncAsync(CancellationToken.None));

        Assert.Equal(10, cachedFileCount());
        Assert.Empty(immich.Downloaded);
    }

    [Fact]
    public async Task Sync_WhenAlbumFetchFails_DeletesNoOrphans()
    {
        for (var i = 1; i <= 5; i++)
        {
            await writeOrphanAsync(900 + i);
        }

        immich.AlbumError = new HttpRequestException("boom");
        Assert.False(await createSyncer(cacheSize: 1).SyncAsync(CancellationToken.None));

        Assert.Equal(5, cachedFileCount());
    }

    [Fact]
    public async Task Sync_DeletesStaleTempFilesButKeepsFreshOnes()
    {
        var stale = Path.Combine(temp.Path, idFor(1) + ".jpg.tmp");
        var fresh = Path.Combine(temp.Path, idFor(2) + ".jpg.tmp");
        await File.WriteAllBytesAsync(stale, [1]);
        await File.WriteAllBytesAsync(fresh, [1]);
        File.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddHours(-2));

        await createSyncer().SyncAsync(CancellationToken.None);

        Assert.False(File.Exists(stale));
        Assert.True(File.Exists(fresh));
    }

    [Fact]
    public async Task Sync_EvictsHiddenCachedPhotosAndNeverRefillsWithThem()
    {
        addImages(30);
        await createSyncer(cacheSize: 10, rotatePercent: 0).SyncAsync(CancellationToken.None);
        var hiddenIds = Directory.GetFiles(temp.Path, "*.jpg").Take(4).Select(f => Path.GetFileNameWithoutExtension(f)).ToList();
        foreach (var id in hiddenIds)
        {
            store.AddHidden(id);
        }

        immich.Downloaded.Clear();
        await createSyncer(cacheSize: 10, rotatePercent: 0).SyncAsync(CancellationToken.None);

        Assert.Equal(10, cachedFileCount());
        Assert.Equal(4, immich.Downloaded.Count);
        foreach (var id in hiddenIds)
        {
            Assert.False(store.HasImage(id));
            Assert.DoesNotContain(id, immich.Downloaded);
        }

        Assert.Equal(10, library.Count);
    }
}
