using HomeSpeaker.Shared;

namespace HomeSpeaker.Server2;

public interface ITagParser
{
    Song CreateSong(string fullPath);
    void UpdateSongTags(string fullPath, string name, string artist, string album);
}
