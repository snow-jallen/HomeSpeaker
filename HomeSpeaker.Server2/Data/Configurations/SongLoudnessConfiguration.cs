using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HomeSpeaker.Server2.Data.Configurations;

public sealed class SongLoudnessConfiguration : IEntityTypeConfiguration<SongLoudness>
{
    public void Configure(EntityTypeBuilder<SongLoudness> builder)
    {
        builder.HasIndex(loudness => loudness.Path)
            .IsUnique();
    }
}
