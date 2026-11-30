using HomeSpeaker.Server2.Services.PlayingPlaylist;
using HomeSpeaker.Shared;

namespace HomeSpeaker.Server2;

public class ChattyMusicPlayer : IMusicPlayer, IDisposable
{
    /// <summary>The <see cref="PlayerEvent"/> message raised when someone skips; play history listens for it.</summary>
    public const string SkippedMessage = "Skipped to next";

    private readonly IMusicPlayer actualPlayer;
    private readonly PlayingPlaylistTracker? playingPlaylist;
    private bool disposed;

    public ChattyMusicPlayer(IMusicPlayer actualPlayer, PlayingPlaylistTracker? playingPlaylist = null)
    {
        this.actualPlayer = actualPlayer;
        this.playingPlaylist = playingPlaylist;
        actualPlayer.PlayerEvent += (_, msg) => PlayerEvent?.Invoke(this, msg);
    }

    public bool StillPlaying => actualPlayer.StillPlaying;

    public PlayerStatus Status => actualPlayer.Status;

    public IEnumerable<Song> SongQueue => actualPlayer.SongQueue;

    public bool RepeatMode
    {
        get => actualPlayer.RepeatMode;
        set => actualPlayer.RepeatMode = value;
    }

    public bool SleepTimerActive => actualPlayer.SleepTimerActive;

    public TimeSpan? SleepTimerRemaining => actualPlayer.SleepTimerRemaining;

    public string? PlaybackProblem => actualPlayer.PlaybackProblem;

    public event EventHandler<string>? PlayerEvent;

    public void ClearQueue()
    {
        actualPlayer.ClearQueue();
        playingPlaylist?.Forget();
        PlayerEvent?.Invoke(this, "Cleared queue");
    }

    public void EnqueueSong(Song song)
    {
        actualPlayer.EnqueueSong(song);
        PlayerEvent?.Invoke(this, "Queued up: " + song.Name);
    }

    public Task<int> GetVolume()
    {
        return actualPlayer.GetVolume();
    }

    public void PlaySong(Song song)
    {
        actualPlayer.PlaySong(song);
        PlayerEvent?.Invoke(this, "Played: " + song.Name);
    }

    public void PlayStream(string streamUrl, string? name = null)
    {
        actualPlayer.PlayStream(streamUrl, name);
        playingPlaylist?.Forget();
        PlayerEvent?.Invoke(this, "Played stream: " + (name ?? streamUrl));
    }

    public void ResumePlay()
    {
        actualPlayer.ResumePlay();
        PlayerEvent?.Invoke(this, "Resumed play.");
    }

    public void SetVolume(int level0to100)
    {
        actualPlayer.SetVolume(level0to100);
        PlayerEvent?.Invoke(this, $"Volume set to {level0to100}");
    }

    public void ShuffleQueue()
    {
        actualPlayer.ShuffleQueue();
        PlayerEvent?.Invoke(this, "Shuffled queue.");
    }

    public void SkipToNext()
    {
        actualPlayer.SkipToNext();
        PlayerEvent?.Invoke(this, SkippedMessage);
    }

    public void Stop()
    {
        actualPlayer.Stop();
        PlayerEvent?.Invoke(this, "Stopped playing.");
    }
    public void UpdateQueue(IEnumerable<string> songs)
    {
        actualPlayer.UpdateQueue(songs);
        PlayerEvent?.Invoke(this, "Updated queue.");
    }

    public void SetSleepTimer(int minutes)
    {
        actualPlayer.SetSleepTimer(minutes);
    }

    public void CancelSleepTimer()
    {
        actualPlayer.CancelSleepTimer();
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (!disposed)
        {
            if (disposing)
            {
                actualPlayer?.Dispose();
            }

            disposed = true;
        }
    }
}
