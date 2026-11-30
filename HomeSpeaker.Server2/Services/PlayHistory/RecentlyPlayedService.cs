using HomeSpeaker.Server2.Data;
using Microsoft.EntityFrameworkCore;

namespace HomeSpeaker.Server2.Services.PlayHistory;

/// <summary>
/// The songs the speaker played most recently (from the <c>Impressions</c> play history), matched to the library by
/// path. Plays of songs no longer in the library are left out.
/// </summary>
public sealed class RecentlyPlayedService(IDbContextFactory<MusicContext> dbFactory, Mp3Library library)
{
    public const int MaxLimit = 200;

    public async Task<IReadOnlyList<RecentlyPlayedItem>> GetAsync(int limit, CancellationToken cancellationToken)
    {
        var take = Math.Clamp(limit, 1, MaxLimit);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var plays = await db.Impressions
            .AsNoTracking()
            .OrderByDescending(i => i.Timestamp)
            .Take(take)
            .Select(i => new { i.SongPath, i.Timestamp })
            .ToListAsync(cancellationToken);
        if (plays.Count == 0)
        {
            return [];
        }

        var songsByPath = new Dictionary<string, HomeSpeaker.Shared.Song>(StringComparer.Ordinal);
        foreach (var song in library.Songs)
        {
            if (song.Path is not null)
            {
                songsByPath.TryAdd(song.Path, song);
            }
        }

        var items = new List<RecentlyPlayedItem>(plays.Count);
        foreach (var play in plays)
        {
            if (songsByPath.TryGetValue(play.SongPath, out var song))
            {
                items.Add(new RecentlyPlayedItem(song.SongId, song.Name, song.Path, song.Album, song.Artist, asUtc(play.Timestamp)));
            }
        }

        return items;
    }

    // Plays are recorded in UTC; SQLite hands them back without a kind.
    private static DateTimeOffset asUtc(DateTime timestamp) =>
        new(DateTime.SpecifyKind(timestamp, DateTimeKind.Utc));
}
