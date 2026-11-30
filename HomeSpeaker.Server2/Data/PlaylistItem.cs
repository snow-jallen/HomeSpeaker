namespace HomeSpeaker.Server2.Data;

public class PlaylistItem
{
    public int Id { get; set; }
    public int PlaylistId { get; set; }
    public string SongPath { get; set; } = string.Empty;
    public int Order { get; set; }
}
