using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HomeSpeaker.Server2.Data.Configurations;

public sealed class PushNotificationDeviceConfiguration : IEntityTypeConfiguration<PushNotificationDevice>
{
    public void Configure(EntityTypeBuilder<PushNotificationDevice> builder)
    {
        builder.Property(device => device.Platform)
            .HasConversion<string>();

        builder.HasIndex(device => device.InstallationId)
            .IsUnique();

        builder.HasIndex(device => device.DeviceToken)
            .IsUnique();

        builder.HasIndex(device => new { device.IsActive, device.Platform });
    }
}
