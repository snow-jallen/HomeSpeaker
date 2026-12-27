using System.Net;
using System.Runtime.InteropServices;
using HomeSpeaker.Server2;
using HomeSpeaker.Server2.Data;
using HomeSpeaker.Server2.Endpoints;
using HomeSpeaker.Server2.Services;
using HomeSpeaker.Server2.Services.AlbumArt;
using HomeSpeaker.Server2.Services.ChurchMusic;
using HomeSpeaker.Server2.Services.LiveActivities;
using HomeSpeaker.Server2.Services.MediaSearch;
using HomeSpeaker.Server2.Services.Photos;
using HomeSpeaker.Server2.Security;
using HomeSpeaker.Server2.Settings;
using HomeSpeaker.Server2.Telemetry;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

// Database-backed settings sit between appsettings.json and environment variables.
builder.Configuration.AddDatabaseSettings(builder.Configuration["SqliteConnectionString"]);
var settingsSource = builder.Configuration.Sources.OfType<DatabaseSettingsConfigurationSource>().SingleOrDefault();
builder.Services.AddSingleton<ISettingsWriter>(new SettingsWriter(settingsSource?.Store, settingsSource?.Provider));
if (settingsSource?.Store is { } settingsStore)
{
    builder.Services.AddSingleton(settingsStore);
}

if (settingsSource?.Provider is { } settingsProvider)
{
    builder.Services.AddSingleton(settingsProvider);
}

// Configure host shutdown timeout
builder.Host.ConfigureHostOptions(options =>
{
    options.ShutdownTimeout = TimeSpan.FromSeconds(5); // 5 second timeout for graceful shutdown
});

builder.AddServiceDefaults();
var logEventCounter = new LogEventCounter(TimeProvider.System);
builder.Logging.AddProvider(logEventCounter);
builder.Services.AddSingleton(logEventCounter);

builder.Services.AddResponseCompression(o => o.EnableForHttps = true);
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents(options =>
    {
        // A disconnected circuit keeps its components (and their timers) alive until this passes. The kiosk
        // reconnects within seconds, and the circuit watchdog reloads it otherwise, so a few minutes is plenty.
        options.DisconnectedCircuitRetentionPeriod = TimeSpan.FromMinutes(3);
    });
// Persist data-protection keys on the media volume so redeploys keep admin cookies and antiforgery tokens valid.
builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(builder.Configuration[ConfigKeys.MediaFolder] ?? throw new MissingConfigException(ConfigKeys.MediaFolder), ".keys")))
    .SetApplicationName("HomeSpeaker");
// Admin PIN cookie (tied to the current PIN, 7 days sliding, 30 days at most), the "Admin" policy and the PIN limiter.
builder.Services.AddAdminAuthentication();
builder.Services.AddSingleton<IAppRestarter, AppRestarter>();
builder.Services.AddHttpClient<LocationSearchService>(client =>
{
    client.BaseAddress = new Uri("https://geocoding-api.open-meteo.com/");
    client.Timeout = TimeSpan.FromSeconds(10);
});
// No base address: the settings page passes the Immich URL the user typed.
builder.Services.AddHttpClient(ImmichAlbumBrowser.ClientName, client => client.Timeout = TimeSpan.FromSeconds(15));
builder.Services.AddSingleton<ImmichAlbumBrowser>();
builder.Services.AddHostedService<MigrationApplier>();
builder.Services.AddHostedService<AirPlayReceiverService>();
builder.Services.AddScoped<HomeSpeakerService>(); // Scoped for Blazor components
builder.Services.AddScoped<HomeSpeaker.Server2.Services.Ui.ToastState>();
builder.Services.AddScoped<PlaylistService>();
builder.Services.AddScoped<HomeSpeaker.Server2.Services.PlaylistSuggestions.PlaylistSuggestionService>();
builder.Services.AddScoped<AutoPlayService>();
builder.Services.AddScoped<OfflineDownloadService>();
builder.Services.AddScoped<HomeSpeaker.Server2.Services.PlayHistory.RecentlyPlayedService>();
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();
builder.Services.AddSingleton<HomeSpeaker.Server2.Services.Anchors.AnchorChangeNotifier>();
builder.Services.AddSingleton<HomeSpeaker.Server2.Services.Anchors.RemoteAnchorCache>();
builder.Services.AddHttpClient(HomeSpeaker.Server2.Services.Anchors.RemoteAnchorStore.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(10));
builder.Services.AddHttpClient(HomeSpeaker.Server2.Services.Anchors.HttpAnchorFeed.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(10));
builder.Services.AddSingleton<HomeSpeaker.Server2.Services.Anchors.HttpAnchorFeed>();
builder.Services.AddSingleton<HomeSpeaker.Server2.Services.Anchors.AnchorFeedSignal>();
builder.Services.AddScoped<HomeSpeaker.Server2.Services.Anchors.LocalAnchorStore>();
builder.Services.AddScoped<HomeSpeaker.Server2.Services.Anchors.RemoteAnchorStore>();

// Reads Anchors:Source on every call, so changing the source in settings reaches pages that are already open.
builder.Services.AddScoped<HomeSpeaker.Server2.Services.Anchors.IAnchorStore, HomeSpeaker.Server2.Services.Anchors.AnchorStoreSelector>();
// Services that live as long as a Blazor circuit (days, on a kiosk) take IDbContextFactory<MusicContext> and open a
// short-lived context per operation. AddDbContextFactory also registers MusicContext itself as scoped, so
// request-scoped code (endpoints, the health check, background scopes) keeps injecting MusicContext.
builder.Services.AddDbContextFactory<MusicContext>(options => options.UseSqlite(builder.Configuration["SqliteConnectionString"]));
builder.Services.AddSingleton<IDataStore, OnDiskDataStore>();
builder.Services.AddSingleton<IFileSource>(_ => new DefaultFileSource(builder.Configuration[ConfigKeys.MediaFolder] ?? throw new MissingConfigException(ConfigKeys.MediaFolder)));
builder.Services.AddSingleton<ITagParser, DefaultTagParser>();
builder.Services.AddSingleton<YoutubeService>();
builder.Services.AddSingleton<HomeSpeaker.Server2.Services.YouTube.IYouTubeDownloader>(sp => sp.GetRequiredService<YoutubeService>());
builder.Services.AddSingleton<HomeSpeaker.Server2.Services.YouTube.YouTubeDownloadQueue>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<HomeSpeaker.Server2.Services.YouTube.YouTubeDownloadQueue>());

// Church Music (/church-music): albums and playlists from churchofjesuschrist.org/media/music, downloaded into playlists.
builder.Services.AddHttpClient(ChurchMusicClient.HttpClientName, client =>
{
    client.BaseAddress = ChurchMusicUrls.Site;
    client.DefaultRequestHeaders.UserAgent.ParseAdd(ChurchMusicClient.UserAgent);
    client.Timeout = TimeSpan.FromSeconds(30);
});
builder.Services.AddHttpClient(ChurchMusicTrackDownloader.HttpClientName, client =>
{
    client.DefaultRequestHeaders.UserAgent.ParseAdd(ChurchMusicClient.UserAgent);
    client.Timeout = TimeSpan.FromMinutes(10);
});
builder.Services.AddSingleton<IChurchMusicCatalog, ChurchMusicClient>();
builder.Services.AddSingleton<IChurchMusicTrackDownloader, ChurchMusicTrackDownloader>();
builder.Services.AddSingleton<IChurchMusicPlaylists, ChurchMusicPlaylists>();
builder.Services.AddSingleton<ChurchMusicDownloadQueue>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ChurchMusicDownloadQueue>());
if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
{
    builder.Services.AddSingleton<WindowsMusicPlayer>();
}
else
{
    builder.Services.AddSingleton<AudioDeviceDetector>();
    builder.Services.AddSingleton<LinuxSoxMusicPlayer>();
}

builder.Services.AddSingleton<IMusicPlayer>(services =>
{
    IMusicPlayer actualPlayer = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
        ? services.GetRequiredService<WindowsMusicPlayer>()
        : services.GetRequiredService<LinuxSoxMusicPlayer>();

    return new ChattyMusicPlayer(actualPlayer, services.GetRequiredService<HomeSpeaker.Server2.Services.PlayingPlaylist.PlayingPlaylistTracker>());
});
builder.Services.AddSingleton<HomeSpeaker.Server2.Services.PlayingPlaylist.PlayingPlaylistTracker>();
builder.Services.AddSingleton<Mp3Library>();
builder.Services.AddSingleton<HomeSpeaker.Server2.Services.Loudness.VolumeLeveler>();
builder.Services.AddSingleton<HomeSpeaker.Server2.Services.Loudness.IVolumeLeveler>(sp => sp.GetRequiredService<HomeSpeaker.Server2.Services.Loudness.VolumeLeveler>());
builder.Services.AddSingleton<HomeSpeaker.Server2.Services.Loudness.ILoudnessMeter, HomeSpeaker.Server2.Services.Loudness.FfmpegLoudnessMeter>();
builder.Services.AddHostedService<HomeSpeaker.Server2.Services.Loudness.LoudnessWorker>();
builder.Services.AddSingleton<ResourceSampler>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ResourceSampler>());
builder.Services.AddHostedService<LifecycleEvents>();
builder.Services.AddHostedService<AutoPlayMonitorService>();
builder.Services.AddHostedService<HomeSpeaker.Server2.Services.PlayHistory.PlayHistoryRecorder>();
builder.Services.AddHostedService<HomeSpeaker.Server2.Services.PlayHistory.SmartPlaylistWorker>();

// Add memory cache for caching services
builder.Services.AddMemoryCache();
builder.Services.AddSingleton(TimeProvider.System);

builder.Services.Configure<PushNotificationOptions>(builder.Configuration.GetSection("PushNotifications"));
builder.Services.Configure<ImmichOptions>(builder.Configuration.GetSection("Immich"));
builder.Services.PostConfigure<ImmichOptions>(options => ImmichOptionsFallback.Apply(options, builder.Configuration));
void configureImmichClient(IServiceProvider sp, HttpClient client, TimeSpan timeout)
{
    var immich = sp.GetRequiredService<IOptions<ImmichOptions>>().Value;
    client.Timeout = timeout;
    if (immich.IsConfigured)
    {
        client.BaseAddress = new Uri(immich.BaseUrl!.TrimEnd('/') + "/");
        client.DefaultRequestHeaders.Add("x-api-key", immich.ApiKey);
    }
}

builder.Services.AddHttpClient<IImmichClient, ImmichClient>((sp, client) => configureImmichClient(sp, client, TimeSpan.FromSeconds(30)));
// Video streams can run for minutes, so they use their own client with no overall timeout.
builder.Services.AddHttpClient(ImmichClient.VideoClientName, (sp, client) => configureImmichClient(sp, client, Timeout.InfiniteTimeSpan));
builder.Services.AddSingleton(sp => new PhotoCacheStore(
    Path.Combine(builder.Configuration[ConfigKeys.MediaFolder] ?? throw new MissingConfigException(ConfigKeys.MediaFolder), ".photo-cache"),
    sp.GetRequiredService<ILogger<PhotoCacheStore>>()));
builder.Services.AddSingleton(sp => new PhotoLibrary(sp.GetRequiredService<PhotoCacheStore>(), sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<IOptions<ImmichOptions>>()));
builder.Services.AddSingleton<PhotoSyncTrigger>();
PhotoSourceKind photoSourceKind(IServiceProvider sp) =>
    PhotoSourceSelector.Resolve(sp.GetRequiredService<IConfiguration>(), sp.GetRequiredService<IOptions<ImmichOptions>>().Value);
builder.Services.AddSingleton<IPhotoSource>(sp =>
{
    if (photoSourceKind(sp) == PhotoSourceKind.Immich)
    {
        return new ImmichPhotoSource(sp.GetRequiredService<IImmichClient>(), sp.GetRequiredService<IOptions<ImmichOptions>>());
    }

    var photosFolder = Path.Combine(builder.Configuration[ConfigKeys.MediaFolder] ?? throw new MissingConfigException(ConfigKeys.MediaFolder), "photos");
    Directory.CreateDirectory(photosFolder);
    return new FolderPhotoSource(photosFolder);
});
builder.Services.AddScoped(sp => new PhotoSyncer(
    sp.GetRequiredService<IPhotoSource>(),
    sp.GetRequiredService<PhotoCacheStore>(),
    sp.GetRequiredService<PhotoLibrary>(),
    sp.GetRequiredService<IOptions<ImmichOptions>>(),
    sp.GetRequiredService<ILogger<PhotoSyncer>>(),
    Random.Shared));
builder.Services.AddHostedService<PhotoSyncWorker>();
builder.Services.AddSingleton<VideoStreamCoordinator>();
builder.Services.AddHostedService(sp => new VideoPrefetcher(
    sp.GetRequiredService<PhotoLibrary>(),
    sp.GetRequiredService<PhotoCacheStore>(),
    sp.GetRequiredService<IImmichClient>(),
    sp.GetRequiredService<IOptions<ImmichOptions>>(),
    sp.GetRequiredService<TimeProvider>(),
    sp.GetRequiredService<VideoStreamCoordinator>(),
    sp.GetRequiredService<ILogger<VideoPrefetcher>>())
{
    FreeSpaceBytes = sp.GetRequiredService<PhotoCacheStore>().GetAvailableFreeSpace,
    SourceIsImmich = photoSourceKind(sp) == PhotoSourceKind.Immich,
});
builder.Services.AddScoped<MediaSearchService>();
builder.Services.AddScoped<PushNotificationService>();
builder.Services.AddHttpClient("ApnsClient", client =>
{
    client.DefaultRequestVersion = HttpVersion.Version20;
    client.DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrHigher;
    client.Timeout = TimeSpan.FromSeconds(15);
});
builder.Services.AddSingleton<ApplePushNotificationSender>();
builder.Services.AddSingleton<IPushNotificationSender>(sp => sp.GetRequiredService<ApplePushNotificationSender>());
builder.Services.AddSingleton<ILiveActivityPushSender>(sp => sp.GetRequiredService<ApplePushNotificationSender>());
builder.Services.AddSingleton<IPlayerStatusProvider, PlayerStatusProvider>();
builder.Services.AddSingleton<PlayerStatusBroadcaster>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<PlayerStatusBroadcaster>());
builder.Services.AddSingleton<LiveActivityRegistry>();
builder.Services.AddSingleton<LiveActivityPushDispatcher>();
builder.Services.AddHostedService<LiveActivityPushWorker>();
builder.Services.AddHostedService<HomeSpeaker.Server2.Services.VolumeMonitorService>();

// Optional features (temperature, blood sugar, forecast, anchors, push alerts): always registered, gated at runtime.
builder.Services.AddFeatureModules();

// Add HttpClient for RadioStreamService (favicon downloads)
builder.Services.AddHttpClient<RadioStreamService>()
    .ConfigurePrimaryHttpMessageHandler(() => PublicOnlyHttpHandler.Create()); // station art URLs come from the open API: no LAN/loopback fetches

// Add HttpClient for ImageSearchService (DDG + Wikipedia image search)
builder.Services.AddHttpClient<ImageSearchService>(client =>
{
    client.DefaultRequestHeaders.UserAgent.ParseAdd(
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
    client.Timeout = TimeSpan.FromSeconds(10);
});

// Album art review (/album-art): find songs without embedded art, suggest covers, embed the ones an admin approves.
builder.Services.AddHttpClient(AlbumArtHttp.LookupClientName, client =>
{
    client.DefaultRequestHeaders.UserAgent.ParseAdd(AlbumArtHttp.UserAgent);
    client.Timeout = TimeSpan.FromSeconds(8);
});
builder.Services.AddHttpClient(AlbumArtHttp.DownloadClientName, client =>
{
    client.DefaultRequestHeaders.UserAgent.ParseAdd(AlbumArtHttp.UserAgent);
    client.Timeout = TimeSpan.FromSeconds(15);
}).ConfigurePrimaryHttpMessageHandler(() => PublicOnlyHttpHandler.Create()); // a pasted cover URL must not reach the LAN
builder.Services.AddSingleton<IAlbumArtSource, ITunesAlbumArtSource>();
builder.Services.AddSingleton<IAlbumArtSource, MusicBrainzAlbumArtSource>();
builder.Services.AddSingleton<IAlbumArtSource, DeezerAlbumArtSource>();
builder.Services.AddSingleton<AlbumArtSearchService>();
builder.Services.AddSingleton<MissingAlbumArtFinder>();
builder.Services.AddSingleton<AlbumArtDownloader>();
builder.Services.AddSingleton<AlbumArtApplier>();
builder.Services.AddSingleton<AlbumArtDismissalStore>();

// A "self" check tagged "live" is already registered by AddServiceDefaults()
// (Extensions.cs AddDefaultHealthChecks) — the Docker HEALTHCHECK hits /alive, which
// runs only "live"-tagged checks (no DB). Here we add just the DB-backed readiness
// check, tagged "ready" so it is excluded from the liveness probe.
builder.Services.AddHealthChecks()
    .AddDbContextCheck<MusicContext>("database", tags: ["ready"]);

// Add browser-specific services for Blazor components
builder.Services.AddSingleton<HomeSpeaker.Server2.Services.PlayerStateService>();
// One poller feeds PlayerStateService for every circuit (instead of a timer per circuit).
builder.Services.AddSingleton<HomeSpeaker.Server2.Services.PlayerStatePoller>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<HomeSpeaker.Server2.Services.PlayerStatePoller>());
builder.Services.AddScoped<HomeSpeaker.Server2.Services.Dashboard.DashboardState>();
// Pauses each circuit's dashboard timers while its browser is disconnected.
builder.Services.AddScoped<Microsoft.AspNetCore.Components.Server.Circuits.CircuitHandler, HomeSpeaker.Server2.Services.Dashboard.DashboardCircuitHandler>();
builder.Services.AddSingleton<HomeSpeaker.Server2.Services.Home.IHomeControl, HomeSpeaker.Server2.Services.Home.NullHomeControl>();
builder.Services.AddScoped<HomeSpeaker.Server2.Services.IBrowserAudioService, HomeSpeaker.Server2.Services.BrowserAudioService>();
builder.Services.AddScoped<HomeSpeaker.Server2.Services.ILocalQueueService, HomeSpeaker.Server2.Services.LocalQueueService>();
builder.Services.AddScoped<HomeSpeaker.Server2.Services.IPlaybackModeService, HomeSpeaker.Server2.Services.PlaybackModeService>();
builder.Services.AddScoped<HomeSpeaker.Server2.Services.ImagePickerService>();
builder.Services.AddScoped<HomeSpeaker.Server2.Services.YouTubeStateService>();

var app = builder.Build();

AdminPinReset.Apply(app.Configuration, settingsSource?.Store, settingsSource?.Provider, app.Logger);

// WAL is stored in the database file, so setting it once is enough. The per-connection PRAGMAs (synchronous, cache,
// temp store, mmap) are applied on every connection open by SqlitePragmaInterceptor.
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<MusicContext>();
    try
    {
        // WAL mode: Better concurrency, faster writes
        db.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");
        app.Logger.LogInformation("SQLite WAL mode set");
    }
    catch (Exception ex)
    {
        app.Logger.LogWarning(ex, "Failed to set SQLite WAL mode, continuing with defaults");
    }
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
}

// API errors are a generic problem+json (logged), never the exception text or the HTML error page.
app.UseApiExceptionHandler();

app.Logger.LogInformation("Starting HomeSpeaker.Server2");

// Household network clients only, known Host names only (DNS rebinding), no cross-site writes (CSRF).
app.UseRequestGuards(app.Configuration);

app.UseResponseCompression();
//app.UseHttpsRedirection();

// Stop browsers from sniffing uploaded files as another type, and from framing the app on other sites.
app.Use(async (context, next) =>
{
    context.Response.Headers.XContentTypeOptions = "nosniff";
    context.Response.Headers.ContentSecurityPolicy = "frame-ancestors 'self'";
    await next(context);
});
// wwwroot is served by MapStaticAssets below (compressed, ETagged, fingerprinted URLs cached for a year).
// Only the station favicons uploaded at runtime live outside it.

// Serve favicons from the media folder (writable volume) at /favicons
var faviconsPath = Path.GetFullPath(Path.Combine(app.Configuration[ConfigKeys.MediaFolder] ?? "/music", "favicons"));
Directory.CreateDirectory(faviconsPath);
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(faviconsPath),
    RequestPath = "/favicons"
});

app.MapHealthChecks("/health", new HealthCheckOptions
{
    ResponseWriter = async (context, report) =>
    {
        context.Response.ContentType = "application/json";
        var response = new
        {
            status = report.Status.ToString(),
            checks = report.Entries.Select(x => new
            {
                name = x.Key,
                status = x.Value.Status.ToString(),
                description = x.Value.Description,
                duration = x.Value.Duration.TotalMilliseconds
            }),
            totalDuration = report.TotalDuration.TotalMilliseconds,
            timestamp = DateTime.UtcNow
        };
        await context.Response.WriteAsJsonAsync(response, context.RequestAborted);
    }
});

// Liveness probe: only "live"-tagged checks run (no DB), so the Docker HEALTHCHECK
// can never be wedged by a slow/contended SQLite database.
app.MapHealthChecks("/alive", new HealthCheckOptions
{
    Predicate = r => r.Tags.Contains("live")
});
app.Use(async (context, next) =>
{
    Kiosk.ApplyQueryOverride(context);
    await next(context);
});
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();
app.MapFeaturesApi();

app.MapFeatureModules();

app.MapMusicApi();

// Map HomeSpeaker REST API endpoints
app.MapHomeSpeakerApi();
app.MapMediaSearchApi();
app.MapPhotoApi();
app.MapAdminApi();
app.MapDiagnosticsApi();
app.MapSettingsApi();

app.MapStreamImageApi();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi(); // /openapi/v1.json
}

// Map Blazor components for SSR and Interactive Server
// Fingerprinted URLs (via @Assets in App.razor) so a deploy never leaves a browser on stale CSS/JS
app.MapStaticAssets();

app.MapRazorComponents<HomeSpeaker.Server2.Components.App>()
    .AddInteractiveServerRenderMode();

app.Run();

public partial class Program
{
}
