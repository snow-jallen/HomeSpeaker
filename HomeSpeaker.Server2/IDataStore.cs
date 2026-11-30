using HomeSpeaker.Shared;

namespace HomeSpeaker.Server2;

public interface IDataStore
{
    /// <summary>
    /// Swaps in a complete new song list at once. Songs keep the <see cref="Song.SongId"/> they carry
    /// (<see cref="Mp3Library"/> assigns stable, path-derived ids with <see cref="Data.SongIds"/>).
    /// </summary>
    void ReplaceAll(IEnumerable<Song> songs);
    void UpdateSong(int songId, string name, string artist, string album);
    IEnumerable<Artist> GetArtists();
    IEnumerable<Album> GetAlbums();
    IEnumerable<Song> GetSongs();
    void Clear();
}
