using HomeSpeaker.Server2.Models;
using HomeSpeaker.Server2.Services;
using HomeSpeaker.Server2.Services.Ui;

namespace HomeSpeaker.Server2.Components.Music.Playlists;

/// <summary>
/// Adds several songs to a playlist one call at a time (the service has no batch add), keeps going past a
/// failed song, and reports the outcome as one toast: "Added 12 songs to “Road trip”", or how many failed.
/// </summary>
public static class PlaylistBulkAdd
{
    public static async Task<int> AddAsync(HomeSpeakerService service, ToastState toasts, ILogger logger, string playlistName, IEnumerable<SongViewModel> songs)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(toasts);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(songs);

        var paths = songs.Select(s => s.Path).OfType<string>().Where(p => p.Length > 0).ToList();
        if (paths.Count == 0)
        {
            toasts.Error("There were no songs to add.");
            return 0;
        }

        var added = 0;
        foreach (var path in paths)
        {
            try
            {
                await service.AddToPlaylistAsync(playlistName, path);
                added++;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Adding {SongPath} to playlist {Playlist} failed", path, playlistName);
            }
        }

        showOutcome(toasts, Message(playlistName, added, paths.Count), added == paths.Count);
        return added;
    }

    /// <summary>The toast text for adding <paramref name="added"/> of <paramref name="total"/> songs.</summary>
    public static string Message(string playlistName, int added, int total) =>
        added == total ? $"Added {CountText.Songs(added)} to “{playlistName}”"
        : added == 0 ? $"Couldn't add to “{playlistName}”"
        : $"Added {added} of {CountText.Songs(total)} to “{playlistName}”; the rest failed";

    private static void showOutcome(ToastState toasts, string message, bool success)
    {
        if (success)
        {
            toasts.Show(message);
        }
        else
        {
            toasts.Error(message);
        }
    }
}
