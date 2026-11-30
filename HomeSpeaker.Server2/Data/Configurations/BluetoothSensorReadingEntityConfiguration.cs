using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HomeSpeaker.Server2.Data.Configurations;

public sealed class BluetoothSensorReadingEntityConfiguration : IEntityTypeConfiguration<BluetoothSensorReadingEntity>
{
    public void Configure(EntityTypeBuilder<BluetoothSensorReadingEntity> builder)
    {
        builder.HasKey(reading => reading.Mac);
    }
}
