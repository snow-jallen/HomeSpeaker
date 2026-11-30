namespace HomeSpeaker.Server2.Settings;

/// <summary>The configuration keys the settings page and <c>/api/settings</c> may read and write.</summary>
public static class SettingKeys
{
    public const string ForecastLatitude = "Forecast:Latitude";
    public const string ForecastLongitude = "Forecast:Longitude";

    public const string PhotoSource = "Photos:Source";
    public const string ImmichBaseUrl = "Immich:BaseUrl";
    public const string ImmichApiKey = "Immich:ApiKey";
    public const string ImmichAlbumId = "Immich:AlbumId";
    public const string SlideSeconds = "Immich:SlideSeconds";
    public const string IdleSeconds = "Ambient:IdleSeconds";

    public const string TemperatureUnit = "Units:Temperature";

    public const string NightscoutUrl = "NIGHTSCOUT_URL";

    public const string TemperatureApiBaseUrl = "Temperature:ApiBaseUrl";
    public const string TemperatureApiKey = "Temperature:ApiKey";
    public const string TemperatureRooms = "Temperature:Rooms";
    public const string TemperatureOutsideRoom = "Temperature:OutsideRoom";
    public const string TemperatureIndoorRoom = "Temperature:IndoorRoom";
    public const string TemperatureWindowAdvice = "Temperature:WindowAdvice";
    public const string TemperatureWindowMinOutside = "Temperature:WindowMinOutside";
    public const string TemperatureThreshold = "TemperatureThreshold";

    /// <summary><c>cloud</c> (Govee API, the default) or <c>bluetooth</c> (speakers scan the sensors themselves).</summary>
    public const string TemperatureSource = "Temperature:Source";

    /// <summary>With Bluetooth: the hub speaker's base URL; empty on the hub itself.</summary>
    public const string TemperatureHubUrl = "Temperature:HubUrl";

    /// <summary>With Bluetooth: optional shared secret the hub requires on posted readings (same value on every speaker).</summary>
    public const string TemperatureHubToken = Services.BleTemperature.HubToken.ConfigKey;

    /// <summary>With Bluetooth: <c>Room: sensor address</c> rules, in the <see cref="TemperatureRooms"/> format.</summary>
    public const string TemperatureBluetoothRooms = "Temperature:BluetoothRooms";
    public const string TemperatureScanSeconds = "Temperature:Bluetooth:ScanSeconds";
    public const string TemperatureScanEverySeconds = "Temperature:Bluetooth:ScanEverySeconds";

    /// <summary>
    /// What the Govee checkbox writes. The service resolves relative paths ("user/devices") against it, so it
    /// carries the API's router path and a trailing slash.
    /// </summary>
    public const string GoveeApiBaseUrl = "https://openapi.api.govee.com/router/api/v1/";

    public const string Anchors = "Features:Anchors";

    /// <summary>Where anchors live: <c>local</c> (this device) or <c>remote</c> (another HomeSpeaker at <see cref="AnchorsRemoteUrl"/>).</summary>
    public const string AnchorsSource = "Anchors:Source";
    public const string AnchorsRemoteUrl = "Anchors:RemoteUrl";

    /// <summary>An external anchor feed (docs/anchor-feed.md), e.g. Metanoeo, merged into this device's anchors.</summary>
    public const string AnchorsFeedName = "Anchors:Feed:Name";
    public const string AnchorsFeedUrl = "Anchors:Feed:Url";
    public const string AnchorsFeedToken = "Anchors:Feed:Token";

    /// <summary>Every editable key, its label and whether it is a write-only secret, in page order.</summary>
    public static IReadOnlyList<(string Key, string Label, bool IsSecret)> All { get; } =
    [
        (ForecastLatitude, "Latitude", false),
        (ForecastLongitude, "Longitude", false),
        (PhotoSource, "Photo source", false),
        (ImmichBaseUrl, "Immich URL", false),
        (ImmichApiKey, "Immich API key", true),
        (ImmichAlbumId, "Immich album", false),
        (SlideSeconds, "Seconds per photo", false),
        (IdleSeconds, "Idle seconds before slideshow", false),
        (TemperatureUnit, "Temperature unit", false),
        (NightscoutUrl, "Nightscout URL", false),
        (TemperatureApiBaseUrl, "Govee API URL", false),
        (TemperatureApiKey, "Govee API key", true),
        (TemperatureRooms, "Rooms", false),
        (TemperatureSource, "Temperature source", false),
        (TemperatureHubUrl, "Temperature hub URL", false),
        (TemperatureHubToken, "Temperature hub token", true),
        (TemperatureBluetoothRooms, "Bluetooth rooms", false),
        (TemperatureScanSeconds, "Bluetooth scan seconds", false),
        (TemperatureScanEverySeconds, "Seconds between Bluetooth scans", false),
        (TemperatureOutsideRoom, "Outside room", false),
        (TemperatureIndoorRoom, "Indoor room", false),
        (TemperatureWindowAdvice, "Window advice", false),
        (TemperatureWindowMinOutside, "Minimum outside temperature", false),
        (TemperatureThreshold, "Window threshold", false),
        (Anchors, "Anchors", false),
        (AnchorsSource, "Anchor source", false),
        (AnchorsRemoteUrl, "Anchor home URL", false),
        (AnchorsFeedName, "Feed name", false),
        (AnchorsFeedUrl, "Feed URL", false),
        (AnchorsFeedToken, "Feed token", true),
    ];

    /// <summary>
    /// True for keys that are only read when HomeSpeaker starts, so a change needs a restart to apply: the photo
    /// source (the <c>IPhotoSource</c> singleton and the video prefetcher pick it once) and every <c>Immich:*</c> key
    /// (bound once into <c>IOptions&lt;ImmichOptions&gt;</c>, the Immich HttpClient's base address and key, the photo
    /// library's cache size and slide length). Everything else is read per request or per worker tick: feature
    /// endpoints are always mapped and gated per request, and the feature workers check their flag on each pass.
    /// </summary>
    public static bool RequiresRestart(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return key.StartsWith("Immich:", StringComparison.OrdinalIgnoreCase)
            || string.Equals(key, PhotoSource, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Keys that must be whole numbers of at least 1.</summary>
    public static IReadOnlySet<string> PositiveIntegers { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        SlideSeconds,
        IdleSeconds,
        TemperatureScanSeconds,
        TemperatureScanEverySeconds,
    };

    /// <summary>Keys that must be numbers, with their inclusive range.</summary>
    public static IReadOnlyDictionary<string, (double Min, double Max)> Numbers { get; } = new Dictionary<string, (double Min, double Max)>(StringComparer.OrdinalIgnoreCase)
    {
        [ForecastLatitude] = (-90, 90),
        [ForecastLongitude] = (-180, 180),
        [TemperatureWindowMinOutside] = (-100, 150),
        [TemperatureThreshold] = (0, 100),
    };
}
