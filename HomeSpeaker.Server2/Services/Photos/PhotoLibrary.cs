using Microsoft.Extensions.Options;

namespace HomeSpeaker.Server2.Services.Photos;

/// <summary>In-memory view of the photo cache. Thread-safe; registered as a singleton.</summary>
public sealed class PhotoLibrary
{
    private const int DefaultCacheSize = 40;

    /// <summary>A photo narrower than 6:5 loses too much to the cover crop on the wide screen, so it gets a <see cref="PortraitStyle"/>.</summary>
    private const double TallAspectLimit = 1.2;

    private readonly PhotoCacheStore store;
    private readonly TimeProvider timeProvider;
    private readonly PhotoCycle cycle;
    private readonly Random random;
    private readonly int cacheSize;
    private readonly Lock gate = new();
    private Dictionary<string, PhotoEntry> photos = new(StringComparer.Ordinal);
    private HashSet<string> tallPhotos = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> videoLastServed = new(StringComparer.Ordinal);
    private long slidesServed;

    public PhotoLibrary(PhotoCacheStore store, TimeProvider timeProvider, IOptions<ImmichOptions> options)
        : this(store, timeProvider, Random.Shared, options.Value.CacheSize)
    {
    }

    public PhotoLibrary(PhotoCacheStore store, TimeProvider timeProvider, Random random, int cacheSize = DefaultCacheSize)
    {
        this.store = store;
        this.timeProvider = timeProvider;
        this.random = random;
        this.cacheSize = Math.Max(0, cacheSize);
        cycle = new PhotoCycle(random);
        Reload();
    }

    /// <summary>Raised (outside the lock) after Next() or Reload(), when the upcoming slide order may have changed.</summary>
    public event Action? UpcomingChanged;

    public int Count
    {
        get
        {
            lock (gate)
            {
                return photos.Count;
            }
        }
    }

    /// <summary>
    /// Rebuilds the visible set: every cached, non-hidden photo, plus a fresh random sample of the non-hidden
    /// videos sized to keep the album's video-to-photo ratio. Videos are never cached, so without sampling an
    /// album with many videos would drown out the photos.
    /// </summary>
    public void Reload() => Reload(excluding: null);

    /// <summary>
    /// <see cref="Reload()"/>, leaving out the cached photos in <paramref name="excluding"/>: the sync drops the ones it
    /// is about to delete from the slide order first, so the slideshow is never handed a photo whose file is gone.
    /// </summary>
    public void Reload(IReadOnlySet<string>? excluding)
    {
        var hidden = store.LoadHidden();
        var manifest = store.LoadManifest();
        var albumVideoCount = manifest.Count(p => p.IsVideo);
        var albumImageCount = manifest.Count - albumVideoCount;

        var visible = manifest
            .Where(p => !p.IsVideo && !hidden.Contains(p.AssetId) && excluding?.Contains(p.AssetId) != true && store.HasImage(p.AssetId))
            .GroupBy(p => p.AssetId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var tall = visible.Keys.Where(isTall).ToHashSet(StringComparer.Ordinal);
        var videos = manifest
            .Where(p => p.IsVideo && !hidden.Contains(p.AssetId))
            .GroupBy(p => p.AssetId, StringComparer.Ordinal)
            .Select(g => g.First())
            .ToList();

        lock (gate)
        {
            var sampleSize = Math.Min(videoSampleSize(visible.Count, albumImageCount, albumVideoCount), videos.Count);
            foreach (var video in sampleVideos(videos, sampleSize))
            {
                visible[video.AssetId] = video;
            }

            photos = visible;
            tallPhotos = tall;
            cycle.SetAvailable(visible.Keys);
            foreach (var id in videoLastServed.Keys.Where(id => !visible.ContainsKey(id)).ToList())
            {
                videoLastServed.Remove(id);
            }
        }

        UpcomingChanged?.Invoke();
    }

    /// <summary>
    /// What the video prefetcher needs, read under one lock: the videos among the next <paramref name="ahead"/> slides, every
    /// visible video, and the served-slide counter with the count at which each video was last served.
    /// </summary>
    public VideoPrefetchSnapshot GetVideoPrefetchSnapshot(int ahead)
    {
        lock (gate)
        {
            return new VideoPrefetchSnapshot(
                cycle.Peek(ahead).Where(id => photos.TryGetValue(id, out var entry) && entry.IsVideo).ToList(),
                photos.Values.Where(p => p.IsVideo).Select(p => p.AssetId).ToHashSet(StringComparer.Ordinal),
                slidesServed,
                new Dictionary<string, long>(videoLastServed, StringComparer.Ordinal));
        }
    }

    private bool isTall(string assetId) =>
        store.TryReadImageSize(assetId, out var width, out var height) && width < height * TallAspectLimit;

    private int videoSampleSize(int visiblePhotos, int albumImageCount, int albumVideoCount)
    {
        if (visiblePhotos == 0 || albumImageCount == 0)
        {
            return Math.Min(albumVideoCount, cacheSize);
        }

        var proportional = (int)Math.Round((double)visiblePhotos * albumVideoCount / albumImageCount, MidpointRounding.AwayFromZero);
        return albumVideoCount > 0 ? Math.Max(1, proportional) : 0;
    }

    /// <summary>Partial Fisher-Yates: draws <paramref name="count"/> distinct videos. Call under the gate (Random is not thread-safe).</summary>
    private List<PhotoEntry> sampleVideos(List<PhotoEntry> videos, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var j = i + random.Next(videos.Count - i);
            (videos[i], videos[j]) = (videos[j], videos[i]);
        }

        return videos.GetRange(0, count);
    }

    public NextPhoto? Next()
    {
        PhotoEntry entry;
        PhotoEntry? partner = null;
        string? portrait = null;
        lock (gate)
        {
            var id = cycle.Next();
            if (id is null)
            {
                return null;
            }

            entry = photos[id];
            slidesServed++;
            if (entry.IsVideo)
            {
                videoLastServed[id] = slidesServed;
            }
            else if (tallPhotos.Contains(id))
            {
                portrait = PortraitStyle.All[random.Next(PortraitStyle.All.Count)];
                if (portrait == PortraitStyle.Pair)
                {
                    // The partner is the next tall photo of this round, so it is not shown again on its own.
                    var partnerId = cycle.TakeNext(tallPhotos.Contains);
                    if (partnerId is null)
                    {
                        portrait = PortraitStyle.Blur;
                    }
                    else
                    {
                        partner = photos[partnerId];
                    }
                }
            }
        }

        UpcomingChanged?.Invoke();

        var now = timeProvider.GetLocalNow();
        var today = new DateTime(now.Year, now.Month, now.Day);
        var layout = OverlayLayoutChooser.Choose(entry) == OverlayLayout.Mirrored ? "mirrored" : "default";
        var place = PhotoCaption.Place(entry);
        var when = PhotoCaption.When(entry.TakenAt, today);
        if (entry.IsVideo)
        {
            return new NextPhoto(entry.AssetId, $"/api/photos/{entry.AssetId}/video", place, when, "default", "video", entry.DurationMs);
        }

        if (portrait is null)
        {
            return new NextPhoto(entry.AssetId, imageUrl(entry), place, when, layout, "photo", null);
        }

        if (partner is not null)
        {
            place = joinDistinct(place, PhotoCaption.Place(partner));
            when = joinDistinct(when, PhotoCaption.When(partner.TakenAt, today))!;
        }

        // The overlay chooser assumes a full-screen cover crop; the blurred and paired styles keep faces off the corners anyway.
        var portraitLayout = portrait is PortraitStyle.Blur or PortraitStyle.Pair ? "default" : layout;
        return new NextPhoto(
            entry.AssetId,
            imageUrl(entry),
            place,
            when,
            portraitLayout,
            "photo",
            null,
            portrait,
            entry.Faces,
            partner is null ? null : new PairedPhoto(partner.AssetId, imageUrl(partner), partner.Faces));
    }

    private static string imageUrl(PhotoEntry entry) => $"/api/photos/{entry.AssetId}.jpg";

    private static string? joinDistinct(string? first, string? second) =>
        string.IsNullOrEmpty(second) || string.Equals(first, second, StringComparison.Ordinal) ? first
        : string.IsNullOrEmpty(first) ? second
        : $"{first} · {second}";

    /// <summary>True only for a currently visible (not hidden) video entry.</summary>
    public bool IsVideo(string assetId)
    {
        lock (gate)
        {
            return photos.TryGetValue(assetId, out var entry) && entry.IsVideo;
        }
    }

    public bool Hide(string assetId)
    {
        if (!PhotoCacheStore.IsValidAssetId(assetId))
        {
            return false;
        }

        lock (gate)
        {
            if (!photos.ContainsKey(assetId))
            {
                return false;
            }
        }

        store.AddHidden(assetId);
        Reload();
        return true;
    }
}
