using HomeSpeaker.Server2.Data.Configurations;
using Microsoft.EntityFrameworkCore;

namespace HomeSpeaker.Server2.Data;

public class MusicContext : DbContext
{
    public MusicContext(DbContextOptions<MusicContext> options) : base(options)
    {

    }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        base.OnConfiguring(optionsBuilder);

        // Every context, however it was built (the app's factory, tests, design-time tools), sets the per-connection PRAGMAs.
        optionsBuilder.AddInterceptors(SqlitePragmaInterceptor.Instance);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Each entity's indexes, keys, conversions and relationships live in its IEntityTypeConfiguration under Data/Configurations.
        modelBuilder.ApplyConfigurationsFromAssembly(
            typeof(MusicContext).Assembly,
            type => type.Namespace == typeof(PlaylistConfiguration).Namespace);
    }

    public DbSet<Playlist> Playlists { get; set; }
    public DbSet<PlaylistItem> PlaylistItems { get; set; }
    public DbSet<Impression> Impressions { get; set; }
    public DbSet<AnchorPersonEntity> AnchorPeople { get; set; }
    public DbSet<AnchorEntity> Anchors { get; set; }
    public DbSet<AnchorPeriodEntity> AnchorPeriods { get; set; }
    public DbSet<AnchorLogEntity> AnchorLogs { get; set; }
    public DbSet<AnchorFeedOutboxEntity> AnchorFeedOutbox { get; set; }
    public DbSet<RadioStream> RadioStreams { get; set; }
    public DbSet<PushNotificationDevice> PushNotificationDevices { get; set; }
    public DbSet<PushNotificationAlertState> PushNotificationAlertStates { get; set; }
    public DbSet<AutoPlaySettingsEntity> AutoPlaySettings { get; set; }
    public DbSet<AutoPlaySourceEntity> AutoPlaySources { get; set; }
    public DbSet<AlbumArtDismissal> AlbumArtDismissals { get; set; }
    public DbSet<BluetoothSensorReadingEntity> BluetoothSensorReadings { get; set; }
    public DbSet<PlaylistSuggestion> PlaylistSuggestions { get; set; }
    public DbSet<SongLoudness> SongLoudness { get; set; }
}
