using HomeSpeaker.Server2.Tests.AlbumArt;
using HomeSpeaker.Shared;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using TagLib;

namespace HomeSpeaker.Server2.Tests.Api;

/// <summary>
/// The real app (<see cref="TestServerFactory"/>) with a <see cref="RecordingMusicPlayer"/> in place of the audio
/// player and a file source whose soft delete stays inside the test's temp folder, plus helpers to put tagged MP3s in
/// the library.
/// </summary>
internal sealed class ApiTestHost : IDisposable
{
    private readonly TestServerFactory factory;

    public ApiTestHost(IDictionary<string, string?>? settings = null, Action<IServiceCollection>? configureServices = null, string? environment = null)
    {
        factory = new TestServerFactory();
        if (environment is not null)
        {
            factory.WithEnvironment(environment);
        }

        if (settings is not null)
        {
            factory.WithSettings(settings);
        }

        DeletedFolder = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(factory.MediaFolder)!, "deleted");
        App = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IMusicPlayer>(Player);
            services.AddSingleton<IFileSource>(new TempFileSource(factory.MediaFolder, DeletedFolder));
            configureServices?.Invoke(services);
        }));
    }

    public RecordingMusicPlayer Player { get; } = new();

    public WebApplicationFactory<Program> App { get; }

    public string MediaFolder => factory.MediaFolder;

    public string DeletedFolder { get; }

    public HttpClient CreateClient() => App.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    /// <summary>Writes a tagged MP3 into the library (optionally with an embedded picture whose frame claims <paramref name="pictureMimeType"/>) and makes the library rescan.</summary>
    public Song AddSong(string fileName, string title, string? artist = null, string? album = null, byte[]? picture = null, string pictureMimeType = "image/jpeg")
    {
        var path = TestMp3.Create(MediaFolder, fileName, title, artist, album);
        if (picture is not null)
        {
            using var file = TagLib.File.Create(path);
            file.Tag.Pictures = [new Picture(new ByteVector(picture)) { Type = PictureType.FrontCover, MimeType = pictureMimeType }];
            file.Save();
        }

        var library = App.Services.GetRequiredService<Mp3Library>();
        library.MarkDirty("test");
        return library.Songs.Single(s => string.Equals(s.Path, path, StringComparison.Ordinal));
    }

    public void Dispose()
    {
        App.Dispose();
        factory.Dispose();
    }

    private sealed class TempFileSource(string rootFolder, string deletedFolder) : IFileSource
    {
        private readonly DefaultFileSource files = new(rootFolder);

        public string RootFolder => rootFolder;

        public IEnumerable<string> GetAllMp3s() => files.GetAllMp3s();

        public void SoftDelete(string path)
        {
            Directory.CreateDirectory(deletedFolder);
            System.IO.File.Move(path, System.IO.Path.Combine(deletedFolder, System.IO.Path.GetFileName(path)));
        }
    }
}
