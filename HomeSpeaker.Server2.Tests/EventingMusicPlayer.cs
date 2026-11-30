using HomeSpeaker.Shared;

namespace HomeSpeaker.Server2.Tests;

/// <summary>A minimal player that keeps a current song, a queue and a stream, and raises <see cref="PlayerEvent"/> like the real ones.</summary>
internal sealed class EventingMusicPlayer : IMusicPlayer
{
    private readonly List<Song> queue = [];
    private Song? current;
    private string? streamName;

    public event EventHandler<string>? PlayerEvent;

    public (string Url, string? Name)? LastStream { get; private set; }

    public bool StillPlaying => current is not null;

    public PlayerStatus Status => new()
    {
        StillPlaying = StillPlaying,
        CurrentSong = current,
        IsStream = streamName is not null,
        StreamName = streamName,
    };

    public IEnumerable<Song> SongQueue => queue.ToArray();

    public bool RepeatMode { get; set; }

    public bool SleepTimerActive => false;

    public TimeSpan? SleepTimerRemaining => null;

    public void PlaySong(Song song)
    {
        current = song;
        streamName = null;
        PlayerEvent?.Invoke(this, "Playing " + song.Name);
    }

    public void PlayStream(string streamUrl, string? name = null)
    {
        current = new Song { Name = name ?? streamUrl, Path = streamUrl };
        streamName = name ?? streamUrl;
        LastStream = (streamUrl, name);
        PlayerEvent?.Invoke(this, "Played stream");
    }

    public void EnqueueSong(Song song)
    {
        if (current is null)
        {
            PlaySong(song);
            return;
        }

        queue.Add(song);
        PlayerEvent?.Invoke(this, "Queued up: " + song.Name);
    }

    public void ClearQueue() => queue.Clear();

    public void ResumePlay() => throw new NotSupportedException();

    public void SkipToNext() => throw new NotSupportedException();

    public void Stop()
    {
        current = null;
        streamName = null;
        PlayerEvent?.Invoke(this, "Stopped playing.");
    }

    public void SetVolume(int level0to100) => throw new NotSupportedException();

    public Task<int> GetVolume() => Task.FromResult(50);

    public void ShuffleQueue() => throw new NotSupportedException();

    public void UpdateQueue(IEnumerable<string> songs) => throw new NotSupportedException();

    public void SetSleepTimer(int minutes) => throw new NotSupportedException();

    public void CancelSleepTimer() => throw new NotSupportedException();

    public void Dispose()
    {
    }
}
