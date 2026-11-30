using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HomeSpeaker.Server2.Data.Configurations;

public sealed class AnchorFeedOutboxEntityConfiguration : IEntityTypeConfiguration<AnchorFeedOutboxEntity>
{
    public void Configure(EntityTypeBuilder<AnchorFeedOutboxEntity> builder)
    {
        builder.HasIndex(entry => new { entry.FeedAnchorId, entry.Date })
            .IsUnique();
    }
}
