using HomeSpeaker.Server2.Models;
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

        // RadioStream indexes
        modelBuilder.Entity<RadioStream>()
            .HasIndex(s => s.PlayCount)
            .IsDescending();

        modelBuilder.Entity<RadioStream>()
            .HasIndex(s => s.DisplayOrder);

        modelBuilder.Entity<RadioStream>()
            .HasIndex(s => s.Name);

        // Playlist indexes
        modelBuilder.Entity<Playlist>()
            .HasIndex(p => p.Name);

        // PlaylistItem indexes
        modelBuilder.Entity<PlaylistItem>()
            .HasIndex(pi => pi.Order);

        modelBuilder.Entity<PlaylistItem>()
            .HasIndex(pi => new { pi.PlaylistId, pi.SongPath });

        // Impression indexes
        modelBuilder.Entity<Impression>()
            .HasIndex(i => i.Timestamp);

        modelBuilder.Entity<Impression>()
            .HasIndex(i => i.SongPath);

        modelBuilder.Entity<Impression>()
            .HasIndex(i => i.PlayedBy);

        // Thumbnail indexes
        modelBuilder.Entity<Thumbnail>()
            .HasIndex(t => new { t.Artist, t.Album });

        modelBuilder.Entity<AnchorEntity>()
            .Property(anchor => anchor.Slot)
            .HasConversion<string>();

        modelBuilder.Entity<AnchorEntity>()
            .HasIndex(anchor => new { anchor.PersonId, anchor.SortOrder });

        modelBuilder.Entity<AnchorEntity>()
            .HasOne(anchor => anchor.Person)
            .WithMany(person => person.Anchors)
            .HasForeignKey(anchor => anchor.PersonId);

        modelBuilder.Entity<AnchorPeriodEntity>()
            .HasIndex(period => new { period.AnchorId, period.From });

        modelBuilder.Entity<AnchorEntity>()
            .HasMany(anchor => anchor.Periods)
            .WithOne()
            .HasForeignKey(period => period.AnchorId);

        modelBuilder.Entity<AnchorLogEntity>()
            .HasIndex(log => new { log.AnchorId, log.Date })
            .IsUnique();

        modelBuilder.Entity<AnchorLogEntity>()
            .HasIndex(log => log.Date);

        modelBuilder.Entity<AnchorEntity>()
            .HasMany(anchor => anchor.Logs)
            .WithOne()
            .HasForeignKey(log => log.AnchorId);

        modelBuilder.Entity<AnchorFeedOutboxEntity>()
            .HasIndex(entry => new { entry.FeedAnchorId, entry.Date })
            .IsUnique();

        modelBuilder.Entity<AutoPlaySourceEntity>()
            .Property(source => source.SourceType)
            .HasConversion<string>();

        modelBuilder.Entity<AutoPlaySourceEntity>()
            .HasIndex(source => new { source.AutoPlaySettingsId, source.SortOrder });

        modelBuilder.Entity<AutoPlaySourceEntity>()
            .HasOne<AutoPlaySettingsEntity>()
            .WithMany(settings => settings.Sources)
            .HasForeignKey(source => source.AutoPlaySettingsId);

        modelBuilder.Entity<PushNotificationDevice>()
            .Property(device => device.Platform)
            .HasConversion<string>();

        modelBuilder.Entity<PushNotificationDevice>()
            .HasIndex(device => device.InstallationId)
            .IsUnique();

        modelBuilder.Entity<PushNotificationDevice>()
            .HasIndex(device => device.DeviceToken)
            .IsUnique();

        modelBuilder.Entity<PushNotificationDevice>()
            .HasIndex(device => new { device.IsActive, device.Platform });

        modelBuilder.Entity<PushNotificationAlertState>()
            .HasKey(state => state.AlertKey);

        modelBuilder.Entity<AlbumArtDismissal>()
            .HasIndex(dismissal => dismissal.GroupKey)
            .IsUnique();

        modelBuilder.Entity<BluetoothSensorReadingEntity>()
            .HasKey(reading => reading.Mac);

        modelBuilder.Entity<PlaylistSuggestion>()
            .Property(suggestion => suggestion.Status)
            .HasConversion<string>();

        modelBuilder.Entity<PlaylistSuggestion>()
            .HasIndex(suggestion => new { suggestion.PlaylistName, suggestion.SongPath })
            .IsUnique();
    }
    public DbSet<Thumbnail> Thumbnails { get; set; }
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
}

public class Thumbnail
{
    public int Id { get; set; }
    public string Artist { get; set; } = string.Empty;
    public string Album { get; set; } = string.Empty;
    public string ThumbnailUrl { get; set; } = string.Empty;
}

public class Playlist
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public bool AlwaysShuffle { get; set; }

    /// <summary>
    /// Set on playlists the server builds from play history (see <c>SmartPlaylistRules</c>);
    /// their songs are replaced on every refresh. Null for playlists people make.
    /// </summary>
    public string? AutoKind { get; set; }

    public List<PlaylistItem> Songs { get; set; } = new();
}

public class PlaylistItem
{
    public int Id { get; set; }
    public int PlaylistId { get; set; }
    public string SongPath { get; set; } = string.Empty;
    public int Order { get; set; }
}

public class Impression
{
    public int Id { get; set; }
    public string SongPath { get; set; } = string.Empty;
    public DateTime Timestamp { get; set; }
    public string PlayedBy { get; set; } = string.Empty;

    /// <summary>True when someone skipped the song before hearing half of it.</summary>
    public bool Skipped { get; set; }

    /// <summary>How much of the song played, when known (older rows don't say).</summary>
    public int? SecondsHeard { get; set; }
}

public class RadioStream
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public string? FaviconFileName { get; set; }
    public int PlayCount { get; set; }
    public int DisplayOrder { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? LastPlayedAt { get; set; }
}

public class AutoPlaySettingsEntity
{
    public int Id { get; set; }
    public int VolumeLevel { get; set; } = 30;
    public int SilenceTimeoutMinutes { get; set; } = 30;
    public List<AutoPlaySourceEntity> Sources { get; set; } = new();
}

public class AutoPlaySourceEntity
{
    public int Id { get; set; }
    public int AutoPlaySettingsId { get; set; }
    public AutoPlaySourceType SourceType { get; set; }
    public string? PlaylistName { get; set; }
    public int? RadioStreamId { get; set; }
    public int SortOrder { get; set; }
}


public class PushNotificationDevice
{
    public int Id { get; set; }
    public string InstallationId { get; set; } = string.Empty;
    public HomeSpeaker.Shared.PushNotificationPlatform Platform { get; set; }
    public string DeviceToken { get; set; } = string.Empty;
    public string? DeviceName { get; set; }
    public string? BundleId { get; set; }
    public bool TemperatureAlertsEnabled { get; set; }
    public bool BloodSugarAlertsEnabled { get; set; }
    public bool IsActive { get; set; }
    public DateTime RegisteredUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
    public DateTime? DeviceTokenUpdatedUtc { get; set; }
    public DateTime? LastNotificationAttemptUtc { get; set; }
    public DateTime? LastSuccessfulNotificationUtc { get; set; }
}

public class PushNotificationAlertState
{
    public string AlertKey { get; set; } = string.Empty;
    public string? ActiveStateKey { get; set; }
    public DateTime? LastSentUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}
