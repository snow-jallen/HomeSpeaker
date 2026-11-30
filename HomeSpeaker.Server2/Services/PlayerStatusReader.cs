using SharedPlayerStatus = HomeSpeaker.Shared.PlayerStatus;
using SharedSong = HomeSpeaker.Shared.Song;

namespace HomeSpeaker.Server2.Services;

/// <summary>Reads the player into the shared <see cref="SharedPlayerStatus"/> the Blazor UI shows. Does not log, so it is safe to poll.</summary>
public static class PlayerStatusReader
{
    public static async Task<SharedPlayerStatus> ReadAsync(IMusicPlayer musicPlayer)
    {
        ArgumentNullException.ThrowIfNull(musicPlayer);
        var status = musicPlayer.Status;
        var currentSong = status?.CurrentSong;

        return new SharedPlayerStatus
        {
            Volume = await musicPlayer.GetVolume(),
            StillPlaying = musicPlayer.StillPlaying,
            PercentComplete = status?.PercentComplete ?? 0,
            Elapsed = status?.Elapsed ?? TimeSpan.Zero,
            Remaining = status?.Remaining ?? TimeSpan.Zero,
            IsStream = status?.IsStream ?? false,
            StreamName = status?.StreamName,
            CurrentSong = currentSong != null ? new SharedSong
            {
                SongId = currentSong.SongId,
                Path = currentSong.Path ?? string.Empty,
                Name = currentSong.Name,
                Artist = currentSong.Artist ?? string.Empty,
                Album = currentSong.Album ?? string.Empty,
            } : null,
        };
    }
}
