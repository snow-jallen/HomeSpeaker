using HomeSpeaker.Shared;
using TagLib;

namespace HomeSpeaker.Server2;

/// <summary>Reads and writes song tags with TagLibSharp (ID3v2, falling back to ID3v1).</summary>
public class DefaultTagParser : ITagParser
{
    public const string UnknownArtist = "[Artist Unknown]";

    private readonly ILogger<DefaultTagParser> logger;

    public DefaultTagParser(ILogger<DefaultTagParser> logger)
    {
        this.logger = logger;
    }

    /// <summary>The title shown for a song without one: the file name without a ".mp3" extension (any case).</summary>
    public static string TitleFromFileName(string fullPath)
    {
        var fileName = Path.GetFileName(fullPath);
        return fileName.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) ? fileName[..^4] : fileName;
    }

    public Song CreateSong(string fullPath)
    {
        // PictureLazy: the library scan never needs the (often large) embedded cover art. Average reads the
        // first audio frame header, so a file that isn't audio at all throws instead of joining the library.
        using var file = TagLib.File.Create(fullPath, ReadStyle.Average | ReadStyle.PictureLazy);
        var tag = file.Tag;

        var title = clean(tag.Title);
        return new Song
        {
            Album = nullIfEmpty(clean(tag.Album)),
            Artist = nullIfEmpty(clean(tag.FirstPerformer)) ?? nullIfEmpty(clean(tag.FirstAlbumArtist)) ?? UnknownArtist,
            Name = title.Length == 0 ? TitleFromFileName(fullPath) : title,
            Path = fullPath
        };
    }

    public void UpdateSongTags(string fullPath, string name, string artist, string album)
    {
        try
        {
            logger.LogInformation("Updating MP3 tags for file: {FullPath}", fullPath);

            using var file = TagLib.File.Create(fullPath);

            // Make sure there is an ID3v2 tag to write to; file.Tag then updates every tag the file has.
            file.GetTag(TagTypes.Id3v2, create: true);
            file.Tag.Title = name;
            file.Tag.Album = album;
            file.Tag.Performers = [artist];
            file.Save();

            logger.LogInformation("Successfully updated MP3 tags for file: {FullPath}", fullPath);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error updating MP3 tags for file: {FullPath}", fullPath);
            throw;
        }
    }

    // ID3 strings sometimes carry NUL padding.
    private static string clean(string? value) => value?.Replace("\0", string.Empty, StringComparison.Ordinal).Trim() ?? string.Empty;

    private static string? nullIfEmpty(string value) => value.Length == 0 ? null : value;
}
