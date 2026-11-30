using System.Globalization;
using HomeSpeaker.Server2.Models;

namespace HomeSpeaker.Server2.Components.Music.Library;

/// <summary>Pure helpers for the Recently Played page.</summary>
public static class RecentPlays
{
    /// <summary>
    /// Folds back-to-back plays of the same song (newest first) into one row with a count, keeping the newest time.
    /// The same song heard again later, after something else, gets its own row.
    /// </summary>
    public static IReadOnlyList<RecentPlayRow> Collapse(IEnumerable<(SongViewModel Song, DateTime? PlayedAtUtc)> playsNewestFirst)
    {
        ArgumentNullException.ThrowIfNull(playsNewestFirst);
        var rows = new List<RecentPlayRow>();
        foreach (var (song, playedAt) in playsNewestFirst)
        {
            if (rows.Count > 0 && sameSong(rows[^1].Song, song))
            {
                var last = rows[^1];
                rows[^1] = last with { Times = last.Times + 1, LastPlayedUtc = last.LastPlayedUtc ?? playedAt };
            }
            else
            {
                rows.Add(new RecentPlayRow(song, 1, playedAt));
            }
        }

        return rows;
    }

    /// <summary>"just now", "5 min ago", "2 h ago", "yesterday", "3 days ago", then the date. Null when the time is unknown.</summary>
    public static string? Ago(DateTime? playedAtUtc, DateTime nowUtc, CultureInfo? culture = null)
    {
        if (playedAtUtc is not { } played)
        {
            return null;
        }

        var utc = played.Kind == DateTimeKind.Local ? played.ToUniversalTime() : DateTime.SpecifyKind(played, DateTimeKind.Utc);
        var age = nowUtc - utc;
        culture ??= CultureInfo.CurrentCulture;
        return age.TotalMinutes switch
        {
            < 1 => "just now",
            < 60 => string.Create(culture, $"{(int)age.TotalMinutes} min ago"),
            _ when age.TotalHours < 24 => string.Create(culture, $"{(int)age.TotalHours} h ago"),
            _ when age.TotalDays < 2 => "yesterday",
            _ when age.TotalDays < 7 => string.Create(culture, $"{(int)age.TotalDays} days ago"),
            _ => utc.ToString("d MMM", culture),
        };
    }

    /// <summary>"Artist • Album", leaving out the album when it just repeats the artist ("Youtube Cache • Youtube Cache").</summary>
    public static string Subtitle(string? artist, string? album) =>
        string.Join(" • ", new[] { artist, album }
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase));

    private static bool sameSong(SongViewModel a, SongViewModel b) =>
        a.Path is not null && b.Path is not null ? string.Equals(a.Path, b.Path, StringComparison.Ordinal) : a.SongId == b.SongId;
}
