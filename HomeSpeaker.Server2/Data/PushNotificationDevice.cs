using HomeSpeaker.Shared;

namespace HomeSpeaker.Server2.Data;

public class PushNotificationDevice
{
    public int Id { get; set; }
    public string InstallationId { get; set; } = string.Empty;
    public PushNotificationPlatform Platform { get; set; }
    public string DeviceToken { get; set; } = string.Empty;
    public string? DeviceName { get; set; }
    public string? BundleId { get; set; }
    public bool TemperatureAlertsEnabled { get; set; }
    public bool BloodSugarAlertsEnabled { get; set; }
    public bool IsActive { get; set; }
    public DateTime RegisteredUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
    public DateTime? DeviceTokenUpdatedUtc { get; set; }
    public DateTime? LastNotificationAttemptUtc { get; set; }
    public DateTime? LastSuccessfulNotificationUtc { get; set; }
}
