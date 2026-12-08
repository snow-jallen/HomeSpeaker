using System.Text.Json;

namespace HomeSpeaker.Server2.Services.ChurchMusic;

/// <summary>
/// Reads a page of <c>/media/music/api?type=songsFilteredList</c>: <c>{"data":[song...],"total":n}</c>, each song with
/// its <c>assets</c> (audio, sheet music, video). Only audio on the Church's own servers is kept.
/// </summary>
public static class ChurchMusicTrackParser
{
    public static ChurchMusicTrackPage Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
        {
            throw new FormatException("The music API's answer has no song list; the site may have changed.");
        }

        var tracks = new List<ChurchMusicTrack>();
        foreach (var song in data.EnumerateArray())
        {
            if (text(song, "slug") is not { Length: > 0 } slug || text(song, "title") is not { } title || string.IsNullOrWhiteSpace(title))
            {
                continue;
            }

            tracks.Add(new ChurchMusicTrack(slug, title.Trim(), artists(song), audio(song)));
        }

        var total = root.TryGetProperty("total", out var t) && t.TryGetInt32(out var n) ? n : tracks.Count;
        return new ChurchMusicTrackPage(tracks, total);
    }

    private static string? artists(JsonElement song)
    {
        if (!song.TryGetProperty("artists", out var people) || people.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var names = people.EnumerateArray().Select(p => text(p, "personName")?.Trim()).Where(n => !string.IsNullOrEmpty(n)).ToList();
        return names.Count == 0 ? null : string.Join(", ", names);
    }

    private static List<ChurchMusicAudio> audio(JsonElement song)
    {
        var found = new List<ChurchMusicAudio>();
        if (!song.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
        {
            return found;
        }

        foreach (var asset in assets.EnumerateArray())
        {
            if (text(asset, "assetType") is { } kind && kind.StartsWith("AUDIO", StringComparison.Ordinal) &&
                ChurchMusicUrls.TryParse(text(asset, "distributionUrl")) is { } url)
            {
                var duration = asset.TryGetProperty("duration", out var d) && d.TryGetInt64(out var ms) && ms > 0
                    ? TimeSpan.FromMilliseconds(ms)
                    : TimeSpan.Zero;
                found.Add(new ChurchMusicAudio(kind, url, duration));
            }
        }

        return found;
    }

    private static string? text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
