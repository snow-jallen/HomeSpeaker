namespace HomeSpeaker.Server2.Data;

public class PushNotificationAlertState
{
    public string AlertKey { get; set; } = string.Empty;
    public string? ActiveStateKey { get; set; }
    public DateTime? LastSentUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}
