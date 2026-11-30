using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HomeSpeaker.Server2.Data.Configurations;

public sealed class RadioStreamConfiguration : IEntityTypeConfiguration<RadioStream>
{
    public void Configure(EntityTypeBuilder<RadioStream> builder)
    {
        builder.HasIndex(s => s.PlayCount)
            .IsDescending();

        builder.HasIndex(s => s.DisplayOrder);

        builder.HasIndex(s => s.Name);
    }
}
