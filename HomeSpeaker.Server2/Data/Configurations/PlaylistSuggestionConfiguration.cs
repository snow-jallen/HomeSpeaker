using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HomeSpeaker.Server2.Data.Configurations;

public sealed class PlaylistSuggestionConfiguration : IEntityTypeConfiguration<PlaylistSuggestion>
{
    public void Configure(EntityTypeBuilder<PlaylistSuggestion> builder)
    {
        builder.Property(suggestion => suggestion.Status)
            .HasConversion<string>();

        builder.HasIndex(suggestion => new { suggestion.PlaylistName, suggestion.SongPath })
            .IsUnique();
    }
}
