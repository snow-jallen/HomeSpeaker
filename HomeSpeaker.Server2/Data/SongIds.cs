using System.Text;
using HomeSpeaker.Shared;

namespace HomeSpeaker.Server2.Data;

/// <summary>
/// Gives every song a <see cref="Song.SongId"/> derived from its path relative to the media folder, so the
/// same file keeps the same id across rescans and restarts (phones and browsers hold ids; list positions
/// shifted whenever a file was added and made them play or delete the wrong song). The id is a 31-bit
/// FNV-1a hash of the relative path; on a collision the paths are taken in ordinal order and the later
/// one probes to the next free id, so the result depends only on the set of paths.
/// </summary>
public static class SongIds
{
    private const uint FnvOffsetBasis = 2166136261;
    private const uint FnvPrime = 16777619;
    private const int IdMask = 0x7FFFFFFF;

    /// <summary>Sets <see cref="Song.SongId"/> on every song in <paramref name="songs"/>.</summary>
    public static void Assign(IReadOnlyList<Song> songs, string? rootFolder)
    {
        ArgumentNullException.ThrowIfNull(songs);

        var keyed = new (string Key, Song Song)[songs.Count];
        for (var i = 0; i < songs.Count; i++)
        {
            keyed[i] = (KeyFor(songs[i].Path, rootFolder), songs[i]);
        }

        Array.Sort(keyed, (a, b) => string.CompareOrdinal(a.Key, b.Key));

        var used = new HashSet<int>(keyed.Length);
        foreach (var (key, song) in keyed)
        {
            var id = Hash(key);
            while (!used.Add(id))
            {
                id = (id + 1) & IdMask;
            }

            song.SongId = id;
        }
    }

    /// <summary>The path the id is derived from: relative to the media folder when inside it, with '/' separators.</summary>
    public static string KeyFor(string? path, string? rootFolder)
    {
        if (string.IsNullOrEmpty(path))
        {
            return string.Empty;
        }

        var key = path;
        if (!string.IsNullOrEmpty(rootFolder))
        {
            var root = rootFolder.TrimEnd('/', '\\');
            if (root.Length > 0
                && path.Length > root.Length + 1
                && path.StartsWith(root, StringComparison.Ordinal)
                && path[root.Length] is '/' or '\\')
            {
                key = path[(root.Length + 1)..];
            }
        }

        return key.Replace('\\', '/');
    }

    /// <summary>FNV-1a over the UTF-8 bytes of <paramref name="key"/>, masked to a non-negative int.</summary>
    public static int Hash(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var hash = FnvOffsetBasis;
        foreach (var b in Encoding.UTF8.GetBytes(key))
        {
            hash ^= b;
            hash *= FnvPrime;
        }

        return (int)(hash & IdMask);
    }
}
