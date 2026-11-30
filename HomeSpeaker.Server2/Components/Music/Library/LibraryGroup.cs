using HomeSpeaker.Server2.Models;

namespace HomeSpeaker.Server2.Components.Music.Library;

/// <summary>
/// An artist or album in the library list, built once per refresh (not a lazy query re-run on every render).
/// Tags written by different tools spell the same name differently ("INSIDEOUT", "Inside Out"), so songs are
/// grouped on the name's letters and digits, ignoring case, and the group shows its most common spelling.
/// </summary>
public sealed record LibraryGroup(string Key, string Name, IReadOnlyList<SongViewModel> Songs)
{
    public bool IsUnnamed => Name.Length == 0;

    public static IReadOnlyList<LibraryGroup> ByArtist(IEnumerable<SongViewModel> songs) => build(songs, s => s.Artist);

    public static IReadOnlyList<LibraryGroup> ByAlbum(IEnumerable<SongViewModel> songs) => build(songs, s => s.Album);

    /// <summary>"Inside Out", "INSIDEOUT" and "inside-out" all give "insideout".</summary>
    public static string KeyFor(string? name)
    {
        var trimmed = name?.Trim() ?? string.Empty;
        var letters = new string([.. trimmed.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant)]);
        return letters.Length > 0 ? letters : trimmed.ToLowerInvariant();
    }

    private static List<LibraryGroup> build(IEnumerable<SongViewModel> songs, Func<SongViewModel, string?> nameOf) =>
        [.. songs
            .GroupBy(s => KeyFor(nameOf(s)), StringComparer.Ordinal)
            .Select(g => new LibraryGroup(g.Key, displayName(g.Select(nameOf)), g.ToList()))
            .OrderBy(g => g.IsUnnamed)
            .ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)];

    // The spelling most songs use; ties go to Mixed Case, then ALL CAPS, then lower case.
    private static string displayName(IEnumerable<string?> names) =>
        names.Select(n => n?.Trim() ?? string.Empty)
            .GroupBy(n => n, StringComparer.Ordinal)
            .OrderByDescending(g => g.Count())
            .ThenByDescending(g => caseScore(g.Key))
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .First().Key;

    private static int caseScore(string name)
    {
        var upper = name.Any(char.IsUpper);
        var lower = name.Any(char.IsLower);
        return upper && lower ? 2 : upper ? 1 : 0;
    }
}
