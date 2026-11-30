using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HomeSpeaker.Server2.Data.Configurations;

public sealed class ImpressionConfiguration : IEntityTypeConfiguration<Impression>
{
    public void Configure(EntityTypeBuilder<Impression> builder)
    {
        builder.HasIndex(i => i.Timestamp);

        builder.HasIndex(i => i.SongPath);

        builder.HasIndex(i => i.PlayedBy);
    }
}
