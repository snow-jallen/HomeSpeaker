using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HomeSpeaker.Server2.Data.Configurations;

public sealed class AlbumArtDismissalConfiguration : IEntityTypeConfiguration<AlbumArtDismissal>
{
    public void Configure(EntityTypeBuilder<AlbumArtDismissal> builder)
    {
        builder.HasIndex(dismissal => dismissal.GroupKey)
            .IsUnique();
    }
}
