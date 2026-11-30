using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HomeSpeaker.Server2.Data.Configurations;

public sealed class AnchorEntityConfiguration : IEntityTypeConfiguration<AnchorEntity>
{
    public void Configure(EntityTypeBuilder<AnchorEntity> builder)
    {
        builder.Property(anchor => anchor.Slot)
            .HasConversion<string>();

        builder.HasIndex(anchor => new { anchor.PersonId, anchor.SortOrder });

        builder.HasOne(anchor => anchor.Person)
            .WithMany(person => person.Anchors)
            .HasForeignKey(anchor => anchor.PersonId);

        builder.HasMany(anchor => anchor.Periods)
            .WithOne()
            .HasForeignKey(period => period.AnchorId);

        builder.HasMany(anchor => anchor.Logs)
            .WithOne()
            .HasForeignKey(log => log.AnchorId);
    }
}
