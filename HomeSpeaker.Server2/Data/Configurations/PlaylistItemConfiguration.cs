using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HomeSpeaker.Server2.Data.Configurations;

public sealed class PlaylistItemConfiguration : IEntityTypeConfiguration<PlaylistItem>
{
    public void Configure(EntityTypeBuilder<PlaylistItem> builder)
    {
        builder.HasIndex(pi => pi.Order);

        builder.HasIndex(pi => new { pi.PlaylistId, pi.SongPath });
    }
}
