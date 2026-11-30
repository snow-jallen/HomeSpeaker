using HomeSpeaker.Server2.Models;

namespace HomeSpeaker.Server2.Data;

public class AutoPlaySourceEntity
{
    public int Id { get; set; }
    public int AutoPlaySettingsId { get; set; }
    public AutoPlaySourceType SourceType { get; set; }
    public string? PlaylistName { get; set; }
    public int? RadioStreamId { get; set; }
    public int SortOrder { get; set; }
}
