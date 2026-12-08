using CliWrap;
using CliWrap.Buffered;
using HomeSpeaker.Server2.Services.AlbumArt;
using TagLib;

namespace HomeSpeaker.Server2.Services.ChurchMusic;

/// <summary>
/// Saves a song from assets.churchofjesuschrist.org. Most are 256 kbps MP3s, saved as they are; the new hymnbook's
/// recordings are AAC (m4a), which ffmpeg turns into MP3 because the library only plays MP3s. Everything is written
/// under a <c>.part</c> name the library ignores and moved into place when tagged, so a half-finished song never shows.
/// </summary>
public sealed class ChurchMusicTrackDownloader : IChurchMusicTrackDownloader
{
    public const string HttpClientName = "ChurchMusicDownload";

    /// <summary>A hymn is under 10 MB; anything near this isn't a song.</summary>
    public const long MaxSongBytes = 200L * 1024 * 1024;

    public const string AlbumArtist = "The Church of Jesus Christ of Latter-day Saints";

    public const string Genre = "Church Music";

    private readonly IHttpClientFactory httpFactory;
    private readonly IConfiguration config;
    private readonly Mp3Library library;
    private readonly ILogger<ChurchMusicTrackDownloader> logger;

    public ChurchMusicTrackDownloader(IHttpClientFactory httpFactory, IConfiguration config, Mp3Library library, ILogger<ChurchMusicTrackDownloader> logger)
    {
        this.httpFactory = httpFactory;
        this.config = config;
        this.library = library;
        this.logger = logger;
    }

    public async Task<AlbumArtImage?> GetCoverAsync(Uri? url, CancellationToken cancellationToken)
    {
        if (!ChurchMusicUrls.IsChurchUrl(url))
        {
            return null;
        }

        try
        {
            using var response = await httpFactory.CreateClient(HttpClientName).GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            return await AlbumArtImage.FromUploadAsync(stream, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or AlbumArtDownloadException or IOException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Could not fetch the Church Music cover {Url}; saving songs without art", url);
            return null;
        }
    }

    public async Task SaveAsync(ChurchMusicSaveRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!ChurchMusicUrls.IsChurchUrl(request.Audio.Url))
        {
            throw new InvalidOperationException($"Not downloading {request.Audio.Url}: it isn't on churchofjesuschrist.org.");
        }

        var folder = Path.GetDirectoryName(request.DestinationPath)!;
        Directory.CreateDirectory(folder);
        YoutubeService.EnsureRoom(new DriveInfo(Path.GetFullPath(folder)).AvailableFreeSpace);

        var partialPath = request.DestinationPath + ".part";
        var sourcePath = request.Audio.IsMp3 ? partialPath : request.DestinationPath + ".source.part";
        try
        {
            await downloadAsync(request.Audio.Url, sourcePath, cancellationToken);
            if (!request.Audio.IsMp3)
            {
                await convertToMp3Async(sourcePath, partialPath, cancellationToken);
            }

            tag(partialPath, request);
            System.IO.File.Move(partialPath, request.DestinationPath);
        }
        finally
        {
            deleteIfThere(partialPath);
            deleteIfThere(sourcePath);
        }

        library.MarkDirty("church-music");
        logger.LogInformation("Saved {Title} to {Destination}", request.Track.Title, request.DestinationPath);
    }

    private async Task downloadAsync(Uri url, string path, CancellationToken cancellationToken)
    {
        using var response = await httpFactory.CreateClient(HttpClientName).GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > MaxSongBytes)
        {
            throw new IOException($"The recording is over {MaxSongBytes / (1024 * 1024)} MB; not saving it.");
        }

        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var destination = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
        {
            total += read;
            if (total > MaxSongBytes)
            {
                throw new IOException($"The recording is over {MaxSongBytes / (1024 * 1024)} MB; not saving it.");
            }

            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
    }

    private async Task convertToMp3Async(string sourcePath, string mp3Path, CancellationToken cancellationToken)
    {
        var ffmpeg = config[ConfigKeys.FFMpegLocation];
        if (string.IsNullOrWhiteSpace(ffmpeg))
        {
            throw new InvalidOperationException("This recording is an m4a file and ffmpeg (needed to convert it to MP3) isn't configured.");
        }

        var result = await Cli.Wrap(ffmpeg)
            .WithArguments(["-nostdin", "-hide_banner", "-loglevel", "error", "-y", "-i", sourcePath, "-vn", "-codec:a", "libmp3lame", "-b:a", "128k", "-f", "mp3", mp3Path])
            .WithValidation(CommandResultValidation.None)
            .ExecuteBufferedAsync(cancellationToken);
        if (result.ExitCode != 0)
        {
            var reason = result.StandardError.Trim();
            throw new IOException("ffmpeg could not convert the recording to MP3" + (reason.Length == 0 ? "." : ": " + reason[..Math.Min(reason.Length, 300)]));
        }
    }

    private void tag(string path, ChurchMusicSaveRequest request)
    {
        try
        {
            using var file = TagLib.File.Create(path, "audio/mpeg", ReadStyle.Average);
            file.Tag.Title = request.Track.Title;
            file.Tag.Performers = [request.Track.Artists ?? AlbumArtist];
            file.Tag.AlbumArtists = [AlbumArtist];
            file.Tag.Album = request.Album;
            file.Tag.Genres = [Genre];
            file.Tag.Track = request.TrackNumber > 0 ? (uint)request.TrackNumber : 0;
            if (request.Cover is { } cover)
            {
                file.Tag.Pictures = [new Picture(new ByteVector(cover.Bytes)) { Type = PictureType.FrontCover, MimeType = cover.MimeType }];
            }

            file.Save();
        }
        catch (Exception ex) when (ex is CorruptFileException or UnsupportedFormatException or IOException)
        {
            logger.LogWarning(ex, "Could not tag {Title}; keeping it untagged", request.Track.Title);
        }
    }

    private static void deleteIfThere(string path)
    {
        if (System.IO.File.Exists(path))
        {
            System.IO.File.Delete(path);
        }
    }
}
