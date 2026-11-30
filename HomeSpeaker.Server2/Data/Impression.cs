namespace HomeSpeaker.Server2.Data;

public class Impression
{
    public int Id { get; set; }
    public string SongPath { get; set; } = string.Empty;
    public DateTime Timestamp { get; set; }
    public string PlayedBy { get; set; } = string.Empty;

    /// <summary>True when someone skipped the song before hearing half of it.</summary>
    public bool Skipped { get; set; }

    /// <summary>How much of the song played, when known (older rows don't say).</summary>
    public int? SecondsHeard { get; set; }
}
