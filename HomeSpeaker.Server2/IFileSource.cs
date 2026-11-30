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

        return Directory.GetFiles(musicFolder, "*.mp3", SearchOption.AllDirectories);
    }

    public void SoftDelete(string path)
    {
        var destFolder = Path.Combine(userProfile, "DeletedMusic");
        if (!Directory.Exists(destFolder))
        {
            Directory.CreateDirectory(destFolder);
        }

        File.Move(path, Path.Combine(destFolder, Path.GetFileName(path)));
    }
}
