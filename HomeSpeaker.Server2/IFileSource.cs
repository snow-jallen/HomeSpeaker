namespace HomeSpeaker.Server2;

public interface IFileSource
{
    IEnumerable<string> GetAllMp3s();
    void SoftDelete(string path);

    string RootFolder { get; }

    /// <summary>
    /// The size and last-write time of <paramref name="path"/>, or null when unknown (the file is then
    /// re-read on every rescan). <see cref="Mp3Library"/> re-reads tags only for files whose stamp changed.
    /// </summary>
    FileStamp? GetStamp(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? new FileStamp(info.Length, info.LastWriteTimeUtc) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}

public class DefaultFileSource : IFileSource
{
    private readonly string rootFolder;
    private readonly string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public DefaultFileSource(string rootFolder)
    {
        this.rootFolder = rootFolder;
    }

    public string RootFolder => rootFolder;

    public IEnumerable<string> GetAllMp3s()
    {
        var musicFolder = rootFolder.Replace("~", userProfile);

        if (!Directory.Exists(musicFolder))
        {
            Directory.CreateDirectory(musicFolder);
        }

        // Dot-folders (.deleted, .photo-cache, .keys) are the app's own, never part of the library.
        return Directory.GetFiles(musicFolder, "*.mp3", SearchOption.AllDirectories)
            .Where(file => !Path.GetRelativePath(musicFolder, file)
                .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Any(segment => segment.StartsWith('.')));
    }

    /// <summary>
    /// Moves the file into <c>.deleted/</c> inside the music folder, keeping its relative path, so a deleted song
    /// stays on the media volume (in the container the user profile is not persisted) and can be put back by hand.
    /// </summary>
    public void SoftDelete(string path)
    {
        var musicFolder = rootFolder.Replace("~", userProfile);
        var relative = Path.GetRelativePath(musicFolder, path);
        if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
        {
            relative = Path.GetFileName(path);
        }

        var destination = Path.Combine(musicFolder, ".deleted", relative);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        if (File.Exists(destination))
        {
            destination = Path.Combine(
                Path.GetDirectoryName(destination)!,
                $"{Path.GetFileNameWithoutExtension(destination)}-{DateTime.UtcNow:yyyyMMddHHmmss}{Path.GetExtension(destination)}");
        }

        File.Move(path, destination);
    }
}
