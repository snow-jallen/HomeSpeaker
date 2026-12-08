using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;

namespace HomeSpeaker.Server2.Services.ChurchMusic;

/// <summary>
/// Reads the library from churchofjesuschrist.org: the catalog from the landing page's embedded data, a collection's songs
/// from the JSON API the site's own pages call. Both are public and need no sign-in. Answers are cached (catalog 6 h,
/// songs 30 min) and concurrent callers share one request.
/// </summary>
public sealed class ChurchMusicClient : IChurchMusicCatalog
{
    public const string HttpClientName = "ChurchMusic";

    /// <summary>The site refuses requests with no User-Agent.</summary>
    public const string UserAgent = "HomeSpeaker/1.0 (+https://github.com/snow-jallen/homespeaker)";

    /// <summary>Songs per API request (the site's own pages ask for 500).</summary>
    public const int PageSize = 500;

    /// <summary>No collection is anywhere near this long (the 1985 hymnbook has 341); stops a runaway paging loop.</summary>
    public const int MaxTracks = 2000;

    private static readonly string[] orderBy = ["bookSongPosition"];
    private static readonly TimeSpan catalogLifetime = TimeSpan.FromHours(6);
    private static readonly TimeSpan tracksLifetime = TimeSpan.FromMinutes(30);

    private readonly IHttpClientFactory httpFactory;
    private readonly IMemoryCache cache;

    public ChurchMusicClient(IHttpClientFactory httpFactory, IMemoryCache cache)
    {
        this.httpFactory = httpFactory;
        this.cache = cache;
    }

    public Task<IReadOnlyList<ChurchMusicCollection>> GetCollectionsAsync(CancellationToken cancellationToken) =>
        cache.GetOrFetchAsync("church-music:catalog", fetchCatalogAsync, _ => catalogLifetime, cancellationToken: cancellationToken);

    public Task<IReadOnlyList<ChurchMusicTrack>> GetTracksAsync(string slug, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(slug);
        return cache.GetOrFetchAsync("church-music:tracks:" + slug, ct => fetchTracksAsync(slug, ct), _ => tracksLifetime, cancellationToken: cancellationToken);
    }

    /// <summary>The API request for one page of a collection's songs, in the collection's order.</summary>
    public static string TracksPath(string slug, int offset)
    {
        var identifier = JsonSerializer.Serialize(new
        {
            lang = "eng",
            limit = PageSize,
            offset,
            orderByKey = orderBy,
            bookQueryList = new[] { slug },
        });
        return "media/music/api?type=songsFilteredList&lang=eng&identifier=" + Uri.EscapeDataString(identifier);
    }

    private async Task<IReadOnlyList<ChurchMusicCollection>> fetchCatalogAsync(CancellationToken cancellationToken)
    {
        var html = await client().GetStringAsync(ChurchMusicUrls.LibraryPath, cancellationToken);
        return ChurchMusicCatalogParser.Parse(html);
    }

    private async Task<IReadOnlyList<ChurchMusicTrack>> fetchTracksAsync(string slug, CancellationToken cancellationToken)
    {
        var http = client();
        var tracks = new List<ChurchMusicTrack>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var offset = 0; offset < MaxTracks; offset += PageSize)
        {
            var json = await http.GetStringAsync(TracksPath(slug, offset), cancellationToken);
            var page = ChurchMusicTrackParser.Parse(json);
            tracks.AddRange(page.Tracks.Where(t => seen.Add(t.Slug)));

            // The API can return fewer than it counts in total (songs it won't list), so stop on a short page too.
            if (page.Tracks.Count < PageSize || offset + PageSize >= page.Total)
            {
                break;
            }
        }

        return tracks;
    }

    private HttpClient client() => httpFactory.CreateClient(HttpClientName);
}
