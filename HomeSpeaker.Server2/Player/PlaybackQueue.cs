using HomeSpeaker.Shared;

namespace HomeSpeaker.Server2.Player;

/// <summary>The songs waiting to play. Thread-safe; every method sees and changes the queue as a whole.</summary>
public sealed class PlaybackQueue
{
    private readonly Lock gate = new();
    private readonly List<Song> songs = [];

    public int Count
    {
        get
        {
            lock (gate)
            {
                return songs.Count;
            }
        }
    }

    public void Enqueue(Song song)
    {
        ArgumentNullException.ThrowIfNull(song);
        lock (gate)
        {
            songs.Add(song);
        }
    }

    public bool TryDequeue([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Song? song)
    {
        lock (gate)
        {
            if (songs.Count == 0)
            {
                song = null;
                return false;
            }

            song = songs[0];
            songs.RemoveAt(0);
            return true;
        }
    }

    public void Clear()
    {
        lock (gate)
        {
            songs.Clear();
        }
    }

    /// <summary>A copy of the queue, next song first.</summary>
    public Song[] Snapshot()
    {
        lock (gate)
        {
            return songs.ToArray();
        }
    }

    public void Shuffle(Random? random = null)
    {
        random ??= Random.Shared;
        lock (gate)
        {
            // Fisher-Yates.
            for (var i = songs.Count - 1; i > 0; i--)
            {
                var j = random.Next(i + 1);
                (songs[i], songs[j]) = (songs[j], songs[i]);
            }
        }
    }

    /// <summary>
    /// Replaces the queue with the library songs at <paramref name="paths"/>, in that order. Paths that are no
    /// longer in the library are skipped rather than failing the whole update; returns how many were skipped.
    /// </summary>
    public int ReplaceWithPaths(IEnumerable<string> paths, IEnumerable<Song> library)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(library);

        var byPath = new Dictionary<string, Song>(StringComparer.Ordinal);
        foreach (var song in library)
        {
            if (song.Path is { } path)
            {
                byPath.TryAdd(path, song);
            }
        }

        var next = new List<Song>();
        var missing = 0;
        foreach (var path in paths)
        {
            if (path is not null && byPath.TryGetValue(path, out var song))
            {
                next.Add(song);
            }
            else
            {
                missing++;
            }
        }

        lock (gate)
        {
            songs.Clear();
            songs.AddRange(next);
        }

        return missing;
    }
}
