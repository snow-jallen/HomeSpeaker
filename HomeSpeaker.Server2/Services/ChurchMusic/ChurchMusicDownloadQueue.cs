using System.Threading.Channels;
using HomeSpeaker.Server2.Services.AlbumArt;

namespace HomeSpeaker.Server2.Services.ChurchMusic;

/// <summary>
/// Downloads Church music collections one at a time on the server, so a long one keeps going after the page closes.
/// Each song goes to <c>{media}/Church Music/{playlist}/{song slug}.mp3</c>; songs already there are skipped, so
/// downloading a collection again only fetches what was added since. When a collection finishes (or is cancelled) its
/// songs are added to the HomeSpeaker playlist of the same name. Pages read <see cref="Snapshot"/> and re-render on
/// <see cref="Changed"/>.
/// </summary>
public sealed class ChurchMusicDownloadQueue : BackgroundService
{
    /// <summary>Collections waiting or downloading at once.</summary>
    public const int MaxPending = 20;

    private const int FinishedToKeep = 50;

    private readonly Channel<ChurchMusicDownload> pending = Channel.CreateUnbounded<ChurchMusicDownload>(new UnboundedChannelOptions { SingleReader = true });
    private readonly List<ChurchMusicDownload> items = [];
    private readonly Lock gate = new();
    private readonly IChurchMusicCatalog catalog;
    private readonly IChurchMusicTrackDownloader downloader;
    private readonly IChurchMusicPlaylists playlists;
    private readonly IConfiguration config;
    private readonly ILogger<ChurchMusicDownloadQueue> logger;
#pragma warning disable CA2213 // Not owned here: ExecuteAsync's loop creates and disposes each one; this only points at it to cancel.
    private CancellationTokenSource? current;
#pragma warning restore CA2213

    public ChurchMusicDownloadQueue(
        IChurchMusicCatalog catalog,
        IChurchMusicTrackDownloader downloader,
        IChurchMusicPlaylists playlists,
        IConfiguration config,
        ILogger<ChurchMusicDownloadQueue> logger)
    {
        this.catalog = catalog;
        this.downloader = downloader;
        this.playlists = playlists;
        this.config = config;
        this.logger = logger;
    }

    /// <summary>Raised from background threads whenever a download is added or changes.</summary>
    public event Action? Changed;

    public IReadOnlyList<ChurchMusicDownload> Snapshot()
    {
        lock (gate)
        {
            return [.. items];
        }
    }

    /// <summary>The collection's download that is waiting or running, if any.</summary>
    public ChurchMusicDownload? FindActive(string slug, ChurchMusicVersion version)
    {
        lock (gate)
        {
            return items.LastOrDefault(i => i.Matches(slug, version) && !i.IsFinished);
        }
    }

    /// <summary>Queues the collection. Null when queued; otherwise why not (already queued, or the queue is full).</summary>
    public string? Enqueue(ChurchMusicCollection collection, ChurchMusicVersion version)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ChurchMusicDownload item;
        lock (gate)
        {
            if (items.Any(i => i.Matches(collection.Slug, version) && !i.IsFinished))
            {
                return $"“{collection.Title}” is already downloading.";
            }

            if (items.Count(i => !i.IsFinished) >= MaxPending)
            {
                return $"{MaxPending} collections are already waiting; try again when some have finished.";
            }

            item = new ChurchMusicDownload(collection, version);
            items.Add(item);
            pending.Writer.TryWrite(item);
        }

        notifyChanged();
        return null;
    }

    /// <summary>Stops one download (keeping the songs it already saved) or takes it out of the line.</summary>
    public void Cancel(ChurchMusicDownload download)
    {
        lock (gate)
        {
            if (download.Status == ChurchMusicDownloadStatus.Queued)
            {
                download.Status = ChurchMusicDownloadStatus.Cancelled;
            }
            else if (download.Status == ChurchMusicDownloadStatus.Downloading)
            {
                current?.Cancel();
            }
        }

        notifyChanged();
    }

    public void ClearFinished()
    {
        lock (gate)
        {
            items.RemoveAll(i => i.IsFinished);
        }

        notifyChanged();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var item in pending.Reader.ReadAllAsync(stoppingToken))
        {
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            lock (gate)
            {
                if (item.Status != ChurchMusicDownloadStatus.Queued)
                {
                    continue;
                }

                item.Status = ChurchMusicDownloadStatus.Downloading;
                current = cancel;
            }

            notifyChanged();
            await runAsync(item, cancel.Token, stoppingToken);

            lock (gate)
            {
                current = null;
                item.Current = null;
                trimFinished();
            }

            notifyChanged();
        }
    }

    private async Task runAsync(ChurchMusicDownload item, CancellationToken cancellationToken, CancellationToken stoppingToken)
    {
        var saved = new List<string>();
        try
        {
            var tracks = await catalog.GetTracksAsync(item.Collection.Slug, cancellationToken);
            item.Total = tracks.Count;
            notifyChanged();

            var mediaFolder = config[ConfigKeys.MediaFolder] ?? throw new InvalidOperationException("MediaFolder isn't configured.");
            var folder = ChurchMusicNames.Folder(mediaFolder, item.PlaylistName);
            AlbumArtImage? cover = null;
            var coverFetched = false;
            for (var i = 0; i < tracks.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var track = tracks[i];
                var destination = Path.Combine(folder, ChurchMusicNames.FileName(track));
                if (System.IO.File.Exists(destination))
                {
                    saved.Add(destination);
                    item.AlreadyHad++;
                    continue;
                }

                if (ChurchMusicAudioPicker.Pick(track, item.Version) is not { } audio)
                {
                    item.Unavailable++;
                    continue;
                }

                if (!coverFetched)
                {
                    cover = await downloader.GetCoverAsync(item.Collection.CoverUrl, cancellationToken);
                    coverFetched = true;
                }

                item.Current = track.Title;
                notifyChanged();
                try
                {
                    await downloader.SaveAsync(new ChurchMusicSaveRequest(track, audio, destination, item.PlaylistName, i + 1, cover), cancellationToken);
                    saved.Add(destination);
                    item.Saved++;
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    logger.LogWarning(ex, "Could not save {Title} from {Collection}", track.Title, item.Collection.Title);
                    item.Failed++;
                    item.Error = $"{track.Title}: {ex.Message}";
                }

                notifyChanged();
            }

            item.Status = item.Failed > 0 && saved.Count == 0 ? ChurchMusicDownloadStatus.Failed : ChurchMusicDownloadStatus.Done;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested && !stoppingToken.IsCancellationRequested)
        {
            item.Status = ChurchMusicDownloadStatus.Cancelled;
        }
        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Church Music download of {Collection} failed", item.Collection.Title);
            item.Error = ex.Message;
            item.Status = ChurchMusicDownloadStatus.Failed;
        }

        // Even a cancelled download keeps what it saved, so put that on the playlist.
        if (saved.Count > 0 && !stoppingToken.IsCancellationRequested)
        {
            try
            {
                await playlists.AddMissingAsync(item.PlaylistName, saved, stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Could not update the {Playlist} playlist", item.PlaylistName);
                item.Error = $"Saved the songs but couldn't update the playlist: {ex.Message}";
            }
        }
    }

    // A page's handler that throws must not stop the downloads (or, from ExecuteAsync, the host).
    private void notifyChanged()
    {
        try
        {
            Changed?.Invoke();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "A Church Music download queue subscriber failed");
        }
    }

    private void trimFinished()
    {
        var excess = items.Count(i => i.IsFinished) - FinishedToKeep;
        for (var i = 0; i < items.Count && excess > 0; i++)
        {
            if (items[i].IsFinished)
            {
                items.RemoveAt(i--);
                excess--;
            }
        }
    }
}
