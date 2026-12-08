using System.Text;
using System.Text.Json;

namespace HomeSpeaker.Server2.Services.ChurchMusic;

/// <summary>
/// Reads the catalog out of the music library's landing page. The page is a React app whose server render embeds its
/// data as <c>window.renderData={...}</c>: a tree of groups and folders whose leaves (<c>musicLibraryItem</c>) are the
/// albums and playlists. Leaves are returned in page order, each once (a few sit in two folders).
/// </summary>
public static class ChurchMusicCatalogParser
{
    private const string Marker = "window.renderData=";
    private const string SectionSeparator = " › ";

    public static IReadOnlyList<ChurchMusicCollection> Parse(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        var start = html.IndexOf(Marker, StringComparison.Ordinal);
        if (start < 0)
        {
            throw new FormatException("The music library page has no catalog data (window.renderData); the site may have changed.");
        }

        // Read exactly one JSON value; the reader stops there, before the </script> that follows it.
        var bytes = Encoding.UTF8.GetBytes(html[(start + Marker.Length)..]);
        var reader = new Utf8JsonReader(bytes);
        using var document = JsonDocument.ParseValue(ref reader);

        if (!document.RootElement.TryGetProperty("data", out var data) ||
            !data.TryGetProperty("libraryData", out var library) ||
            !library.TryGetProperty("entries", out var entries) ||
            entries.ValueKind != JsonValueKind.Array)
        {
            throw new FormatException("The music library page's data has no catalog entries; the site may have changed.");
        }

        var collections = new List<ChurchMusicCollection>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        walk(entries, [], collections, seen);
        return collections;
    }

    private static void walk(JsonElement entries, List<string> path, List<ChurchMusicCollection> collections, HashSet<string> seen)
    {
        foreach (var entry in entries.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var title = text(entry, "title");
            if (entry.TryGetProperty("entries", out var children) && children.ValueKind == JsonValueKind.Array)
            {
                path.Add(title ?? string.Empty);
                walk(children, path, collections, seen);
                path.RemoveAt(path.Count - 1);
                continue;
            }

            if (text(entry, "$model") != "musicLibraryItem" || text(entry, "slug") is not { Length: > 0 } slug || string.IsNullOrWhiteSpace(title))
            {
                continue;
            }

            if (seen.Add(slug))
            {
                var section = string.Join(SectionSeparator, path.Where(p => p.Length > 0));
                collections.Add(new ChurchMusicCollection(slug, title.Trim(), section, cover(entry)));
            }
        }
    }

    // The 400 px rendition is plenty for embedded art; fall back to whatever is there.
    private static Uri? cover(JsonElement entry)
    {
        if (!entry.TryGetProperty("bookThumbnail", out var thumbnail) || thumbnail.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var urls = new List<string>();
        if (thumbnail.TryGetProperty("renditions", out var renditions) && renditions.ValueKind == JsonValueKind.Array)
        {
            urls.AddRange(renditions.EnumerateArray().Select(r => text(r, "distributionUrl")).OfType<string>());
        }

        var best = urls.FirstOrDefault(u => u.Contains("/full/400,", StringComparison.Ordinal)) ?? urls.FirstOrDefault() ?? text(thumbnail, "distributionUrl");
        return ChurchMusicUrls.TryParse(best);
    }

    private static string? text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
