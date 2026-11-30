using System.Diagnostics.CodeAnalysis;
using HomeSpeaker.Server2.Services.YouTube;
using TagLib;
using YoutubeExplode;
using YoutubeExplode.Common;
using YoutubeExplode.Converter;
using YoutubeExplode.Search;
using YoutubeExplode.Videos;
using YoutubeExplode.Videos.Streams;
using TagFile = TagLib.File;

namespace HomeSpeaker.Server2.Services;

public class YoutubeService : IYouTubeDownloader, IDisposable
{
    public YoutubeService(IConfiguration config, ILogger<YoutubeService> logger, Mp3Library library, TimeProvider timeProvider)
    {
        this.config = config;
        this.logger = logger;
        this.library = library;
        this.timeProvider = timeProvider;
    }

#pragma warning disable CA2213 // YoutubeClient does not implement IDisposable — false positive
    private readonly YoutubeClient client = new();
#pragma warning restore CA2213
    private readonly IConfiguration config;
    private readonly ILogger<YoutubeService> logger;
    private readonly Mp3Library library;
    private readonly TimeProvider timeProvider;
    private bool disposed;

    /// <summary>A pasted playlist link queues at most this many videos.</summary>
    public const int MaxPlaylistVideos = 500;

    /// <summary>A download doesn't start with less free space than this on the media volume.</summary>
    public const long MinFreeBytes = 1L * 1024 * 1024 * 1024;

    /// <summary>Throws when <paramref name="availableBytes"/> is under <see cref="MinFreeBytes"/>.</summary>
    public static void EnsureRoom(long availableBytes)
    {
        if (availableBytes < MinFreeBytes)
        {
            throw new IOException($"Less than 1 GB free on the music drive ({availableBytes / (1024 * 1024)} MB); not downloading.");
        }
    }

    public async Task<IEnumerable<VideoDto>> SearchAsync(string searchTerm, int maxItems = 50)
    {
        List<VideoDto> results = new();
        await foreach (var batch in client.Search.GetResultBatchesAsync(searchTerm))
        {
            foreach (var result in batch.Items)
            {
                switch (result)
                {
                    case VideoSearchResult v:
                        results.Add(new VideoDto(v.Title, v.Id, v.Url, v.Thumbnails.Count > 0 ? v.Thumbnails[0]?.Url : null, v.Author?.ChannelTitle, v.Duration));
                        break;
                        //case PlaylistSearchResult p:
                        //    results.Add(new Video(p.Title, p.Url, p.Thumbnails.FirstOrDefault()?.Url, p.Author?.ChannelTitle, TimeSpan.Zero));
                        //    break;
                        //case ChannelSearchResult c:
                        //    results.Add(new Video(c.Title, c.Url, c.Thumbnails.FirstOrDefault()?.Url, "Author Unlisted", TimeSpan.Zero));
                        //    break;
                }

                if (results.Count > maxItems)
                {
                    return results;
                }
            }
        }

        return results;
    }

    public bool IsFfmpegAvailable()
    {
        var ffmpegLocation = config[ConfigKeys.FFMpegLocation];
        if (string.IsNullOrWhiteSpace(ffmpegLocation))
        {
            return false;
        }

        // Check absolute path first, then fall back to PATH resolution
        if (Path.IsPathRooted(ffmpegLocation))
        {
            return System.IO.File.Exists(ffmpegLocation);
        }

        // For relative/name-only values like "ffmpeg.exe", check via PATH
        try
        {
            using var process = new System.Diagnostics.Process();
            process.StartInfo = new System.Diagnostics.ProcessStartInfo
            {
                FileName = ffmpegLocation,
                Arguments = "-version",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            process.Start();
            process.WaitForExit(2000);
            return process.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    public async Task<string?> GetBestAudioStreamUrlAsync(string videoId)
    {
        var manifest = await client.Videos.Streams.GetManifestAsync(VideoId.Parse(videoId));
        var audioStream = manifest.GetAudioOnlyStreams().GetWithHighestBitrate();
        return audioStream?.Url;
    }

    /// <summary>Looks up the video, or every video on the playlist (up to <see cref="MaxPlaylistVideos"/>), a pasted link points at.</summary>
    public async Task<YouTubeLinkContents> ResolveLinkAsync(YouTubeLink link, CancellationToken cancellationToken = default)
    {
        if (link.PlaylistId is { } playlistId)
        {
            var playlist = await client.Playlists.GetAsync(playlistId, cancellationToken);
            var videos = new List<VideoDto>();
            await foreach (var v in client.Playlists.GetVideosAsync(playlistId, cancellationToken))
            {
                videos.Add(new VideoDto(v.Title, v.Id, v.Url, v.Thumbnails.Count > 0 ? v.Thumbnails[0].Url : null, v.Author?.ChannelTitle, v.Duration));
                if (videos.Count >= MaxPlaylistVideos)
                {
                    break;
                }
            }

            return new YouTubeLinkContents(playlist.Title, videos);
        }

        var video = await client.Videos.GetAsync(VideoId.Parse(link.VideoId!), cancellationToken);
        var dto = new VideoDto(video.Title, video.Id, video.Url, video.Thumbnails.Count > 0 ? video.Thumbnails[0].Url : null, video.Author.ChannelTitle, video.Duration);
        return new YouTubeLinkContents(null, [dto]);
    }

    /// <inheritdoc />
    public async Task<bool> DownloadAsync(YouTubeDownloadRequest request, IProgress<double> progress, CancellationToken cancellationToken)
    {
        if (VideoId.TryParse(request.VideoId) is not { } videoId)
        {
            throw new ArgumentException($"'{request.VideoId}' isn't a YouTube video id.", nameof(request));
        }

        var folder = Path.Combine(config[ConfigKeys.MediaFolder]!, "YouTube Cache");
        if (!string.IsNullOrWhiteSpace(request.Collection))
        {
            folder = Path.Combine(folder, SafeFileName.From(request.Collection));
        }

        Directory.CreateDirectory(folder);
        var destinationPath = Path.Combine(folder, SafeFileName.From($"{request.Title}.mp3"));
        if (System.IO.File.Exists(destinationPath))
        {
            logger.LogInformation("Skipping {Title}: {Destination} already exists", request.Title, destinationPath);
            return false;
        }

        var ffmpegLocation = config[ConfigKeys.FFMpegLocation] ?? throw new InvalidOperationException("Missing ffmeg path in config: " + ConfigKeys.FFMpegLocation);
        EnsureRoom(new DriveInfo(Path.GetFullPath(folder)).AvailableFreeSpace);

        // Download beside the destination under a name the library's *.mp3 watcher ignores, then move it
        // into place, so a half-finished or cancelled download never shows up as a song.
        var partialPath = destinationPath + ".part";
        logger.LogInformation("Beginning to cache {Title}", request.Title);
        try
        {
            await client.Videos.DownloadAsync(videoId, partialPath, o => o
                .SetFFmpegPath(ffmpegLocation)
                .SetContainer(Container.Mp3)
                .SetPreset(ConversionPreset.Medium), progress, cancellationToken);

            try
            {
                using var mediaFile = MediaFile.Create(partialPath, "audio/mpeg", timeProvider);
                mediaFile.SetArtist("YouTube");
                mediaFile.SetAlbum(request.Collection ?? (string.IsNullOrWhiteSpace(request.Channel) ? "YouTube" : request.Channel));
                mediaFile.SetTitle(request.Title);
                if (request.TrackNumber is int track and > 0)
                {
                    mediaFile.SetTrack((uint)track);
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not tag {Title}; keeping it untagged", request.Title);
            }

            System.IO.File.Move(partialPath, destinationPath);
        }
        finally
        {
            if (System.IO.File.Exists(partialPath))
            {
                System.IO.File.Delete(partialPath);
            }
        }

        library.MarkDirty("youtube-cached");
        logger.LogInformation("Finished caching {Title}.  Saved to {Destination}", request.Title, destinationPath);
        return true;
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (!disposed)
        {
            if (disposing)
            {
                // YoutubeClient does not implement IDisposable — nothing to dispose
            }

            disposed = true;
        }
    }
}

public record VideoDto(string Title, string Id, string Url, string? Thumbnail, string? Author, TimeSpan? Duration);

/// <summary>
/// Metadata associated with a YouTube video.
/// </summary>
public class Video : IVideo
{
    /// <inheritdoc />
    public VideoId Id { get; }

    /// <inheritdoc />
    public string Url => $"https://www.youtube.com/watch?v={Id}";

    /// <inheritdoc />
    public string Title { get; }

    /// <inheritdoc />
    public Author Author { get; }

    /// <summary>
    /// Video upload date.
    /// </summary>
    public DateTimeOffset UploadDate { get; }

    /// <summary>
    /// Video description.
    /// </summary>
    public string Description { get; }

    /// <inheritdoc />
    public TimeSpan? Duration { get; }

    /// <inheritdoc />
    public IReadOnlyList<Thumbnail> Thumbnails { get; }

    /// <summary>
    /// Available search keywords for the video.
    /// </summary>
    public IReadOnlyList<string> Keywords { get; }

    /// <summary>
    /// Engagement statistics for the video.
    /// </summary>
    public Engagement Engagement { get; }

    /// <summary>
    /// Initializes an instance of <see cref="Video" />.
    /// </summary>
    public Video(
        VideoId id,
        string title,
        Author author,
        DateTimeOffset uploadDate,
        string description,
        TimeSpan? duration,
        IReadOnlyList<Thumbnail> thumbnails,
        IReadOnlyList<string> keywords,
        Engagement engagement)
    {
        Id = id;
        Title = title;
        Author = author;
        UploadDate = uploadDate;
        Description = description;
        Duration = duration;
        Thumbnails = thumbnails;
        Keywords = keywords;
        Engagement = engagement;
    }

    /// <inheritdoc />
    [ExcludeFromCodeCoverage]
    public override string ToString() => $"Video ({Title})";
}

internal sealed partial class MediaFile : IDisposable
{
    private readonly TagFile file;
    private readonly TimeProvider timeProvider;

    public MediaFile(TagFile file, TimeProvider timeProvider)
    {
        this.file = file;
        this.timeProvider = timeProvider;
    }

    public void SetThumbnail(byte[] thumbnailData) =>
        file.Tag.Pictures = new IPicture[] { new Picture(thumbnailData) };

    public void SetArtist(string artist) =>
        file.Tag.Performers = new[] { artist };

    public void SetArtistSort(string artistSort) =>
        file.Tag.PerformersSort = new[] { artistSort };

    public void SetTitle(string title) =>
        file.Tag.Title = title;

    public void SetAlbum(string album) =>
        file.Tag.Album = album;

    public void SetTrack(uint track) =>
        file.Tag.Track = track;

    public void SetDescription(string description) =>
        file.Tag.Description = description;

    public void SetComment(string comment) =>
        file.Tag.Comment = comment;

    public void Dispose()
    {
        file.Tag.DateTagged = timeProvider.GetUtcNow().UtcDateTime;
        file.Save();
        file.Dispose();
    }

    public static MediaFile Create(string filePath, string mimeType, TimeProvider timeProvider) =>
        new(TagFile.Create(filePath, mimeType, ReadStyle.Average), timeProvider);
}
