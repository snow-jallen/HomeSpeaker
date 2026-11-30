using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HomeSpeaker.Server2.Data.Configurations;

public sealed class AnchorPeriodEntityConfiguration : IEntityTypeConfiguration<AnchorPeriodEntity>
{
    public void Configure(EntityTypeBuilder<AnchorPeriodEntity> builder)
    {
        builder.HasIndex(period => new { period.AnchorId, period.From });
    }
}
