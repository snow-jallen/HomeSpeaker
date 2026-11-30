namespace HomeSpeaker.Server2.Data;

public class Thumbnail
{
    public int Id { get; set; }
    public string Artist { get; set; } = string.Empty;
    public string Album { get; set; } = string.Empty;
    public string ThumbnailUrl { get; set; } = string.Empty;
}
