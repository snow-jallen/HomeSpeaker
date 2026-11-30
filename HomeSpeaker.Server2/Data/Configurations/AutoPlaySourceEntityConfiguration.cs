using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HomeSpeaker.Server2.Data.Configurations;

public sealed class AutoPlaySourceEntityConfiguration : IEntityTypeConfiguration<AutoPlaySourceEntity>
{
    public void Configure(EntityTypeBuilder<AutoPlaySourceEntity> builder)
    {
        builder.Property(source => source.SourceType)
            .HasConversion<string>();

        builder.HasIndex(source => new { source.AutoPlaySettingsId, source.SortOrder });

        builder.HasOne<AutoPlaySettingsEntity>()
            .WithMany(settings => settings.Sources)
            .HasForeignKey(source => source.AutoPlaySettingsId);
    }
}
