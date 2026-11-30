namespace HomeSpeaker.Server2.Data;

public class AutoPlaySettingsEntity
{
    public int Id { get; set; }
    public int VolumeLevel { get; set; } = 30;
    public int SilenceTimeoutMinutes { get; set; } = 30;
    public List<AutoPlaySourceEntity> Sources { get; set; } = new();
}
