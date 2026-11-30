using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HomeSpeaker.Server2.Data.Configurations;

public sealed class AnchorLogEntityConfiguration : IEntityTypeConfiguration<AnchorLogEntity>
{
    public void Configure(EntityTypeBuilder<AnchorLogEntity> builder)
    {
        builder.HasIndex(log => new { log.AnchorId, log.Date })
            .IsUnique();

        builder.HasIndex(log => log.Date);
    }
}
