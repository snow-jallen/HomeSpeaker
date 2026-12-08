using HomeSpeaker.Server2.Data;
using Microsoft.EntityFrameworkCore;

namespace HomeSpeaker.Server2.Services.ChurchMusic;

/// <summary>Adds downloaded songs to their playlist through <see cref="PlaylistService"/> (scoped, so one scope per call).</summary>
public sealed class ChurchMusicPlaylists : IChurchMusicPlaylists
{
    private readonly IDbContextFactory<MusicContext> dbFactory;
    private readonly IServiceScopeFactory scopes;

    public ChurchMusicPlaylists(IDbContextFactory<MusicContext> dbFactory, IServiceScopeFactory scopes)
    {
        this.dbFactory = dbFactory;
        this.scopes = scopes;
    }

    public async Task AddMissingAsync(string playlistName, IReadOnlyList<string> songPaths, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(songPaths);
        if (songPaths.Count == 0)
        {
            return;
        }

        HashSet<string> already;
        await using (var db = await dbFactory.CreateDbContextAsync(cancellationToken))
        {
            already = (await db.PlaylistItems
                .Where(i => db.Playlists.Any(p => p.Id == i.PlaylistId && p.Name == playlistName))
                .Select(i => i.SongPath)
                .ToListAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);
        }

        var missing = songPaths.Where(p => !already.Contains(p)).Distinct(StringComparer.Ordinal).ToList();
        if (missing.Count == 0)
        {
            return;
        }

        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PlaylistService>().AppendSongsToPlaylistAsync(playlistName, missing);
    }
}
