using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HomeSpeaker.Server2.Data.Configurations;

public sealed class PushNotificationAlertStateConfiguration : IEntityTypeConfiguration<PushNotificationAlertState>
{
    public void Configure(EntityTypeBuilder<PushNotificationAlertState> builder)
    {
        builder.HasKey(state => state.AlertKey);
    }
}
