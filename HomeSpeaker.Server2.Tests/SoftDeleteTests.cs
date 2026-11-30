namespace HomeSpeaker.Server2.Tests;

public sealed class SoftDeleteTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "hs-softdelete-" + Guid.NewGuid().ToString("N"));

    public SoftDeleteTests()
    {
        Directory.CreateDirectory(Path.Combine(root, "Artist", "Album"));
    }

    [Fact]
    public void DeletedSongMovesIntoTheMusicFolderAndLeavesTheLibrary()
    {
        var song = Path.Combine(root, "Artist", "Album", "song.mp3");
        File.WriteAllText(song, "x");
        var source = new DefaultFileSource(root);

        source.SoftDelete(song);

        Assert.False(File.Exists(song));
        Assert.True(File.Exists(Path.Combine(root, ".deleted", "Artist", "Album", "song.mp3")));
        Assert.Empty(source.GetAllMp3s());
    }

    [Fact]
    public void DeletingTheSameNameTwiceKeepsBothCopies()
    {
        var source = new DefaultFileSource(root);
        var song = Path.Combine(root, "Artist", "Album", "song.mp3");
        File.WriteAllText(song, "first");
        source.SoftDelete(song);
        File.WriteAllText(song, "second");

        source.SoftDelete(song);

        Assert.Equal(2, Directory.GetFiles(Path.Combine(root, ".deleted", "Artist", "Album")).Length);
    }

    [Fact]
    public void DotFoldersAreNeverPartOfTheLibrary()
    {
        Directory.CreateDirectory(Path.Combine(root, ".photo-cache"));
        File.WriteAllText(Path.Combine(root, ".photo-cache", "hidden.mp3"), "x");
        File.WriteAllText(Path.Combine(root, "Artist", "Album", "visible.mp3"), "x");

        var files = new DefaultFileSource(root).GetAllMp3s().ToList();

        Assert.Equal([Path.Combine(root, "Artist", "Album", "visible.mp3")], files);
    }

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
