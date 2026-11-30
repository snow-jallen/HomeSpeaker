using HomeSpeaker.Shared;

namespace HomeSpeaker.Server2;

public interface IMusicPlayer : IDisposable
{
    void PlaySong(Song song);
    void PlayStream(string streamUrl, string? name = null);
    bool StillPlaying { get; }
    void EnqueueSong(Song song);
    PlayerStatus Status { get; }
    IEnumerable<Song> SongQueue { get; }
    void ClearQueue();
    void ResumePlay();
    void SkipToNext();
    void Stop();
    void SetVolume(int level0to100);
    Task<int> GetVolume();
    void ShuffleQueue();
    void UpdateQueue(IEnumerable<string> songs);
    bool RepeatMode { get; set; }
    void SetSleepTimer(int minutes);
    void CancelSleepTimer();
    bool SleepTimerActive { get; }
    TimeSpan? SleepTimerRemaining { get; }

    /// <summary>
    /// Why playback isn't working right now (the audio device keeps failing and the queue is on hold, or a
    /// radio stream dropped and is reconnecting), or null. The same text is raised through <see cref="PlayerEvent"/>.
    /// </summary>
    string? PlaybackProblem => null;

    event EventHandler<string> PlayerEvent;

    static readonly char[] Separators = new char[] { ' ', '%', '[', ']' };
}
