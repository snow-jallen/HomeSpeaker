namespace HomeSpeaker.Server2.Services;

/// <summary>
/// Stops local playback while an AirPlay session is active, as reported in <c>/tmp/airplay-shared/state</c>
/// ("ACTIVE" or anything else). Nothing in this repo writes that file yet (shairport-sync would need a
/// session start/end hook, see <c>scripts/start-shairport.sh</c>), so this mostly sleeps: it checks every
/// <see cref="IdlePollInterval"/> until the file appears. It used to also read a metadata pipe next to it;
/// opening a FIFO blocks until a writer shows up, so that is gone until something actually writes metadata.
/// </summary>
public class AirPlayReceiverService : BackgroundService
{
    public const string AirPlayStatePath = "/tmp/airplay-shared/state";

    /// <summary>How often to look for the state file while it doesn't exist.</summary>
    public static readonly TimeSpan IdlePollInterval = TimeSpan.FromSeconds(5);

    /// <summary>How often to read the state file once it exists.</summary>
    public static readonly TimeSpan ActivePollInterval = TimeSpan.FromSeconds(1);

    private const int MaxStateBytes = 64;

    private readonly ILogger<AirPlayReceiverService> logger;
    private readonly IMusicPlayer musicPlayer;
    private readonly string statePath;
    private bool airplayActive;

    public AirPlayReceiverService(ILogger<AirPlayReceiverService> logger, IMusicPlayer musicPlayer)
        : this(logger, musicPlayer, AirPlayStatePath)
    {
    }

    public AirPlayReceiverService(ILogger<AirPlayReceiverService> logger, IMusicPlayer musicPlayer, string statePath)
    {
        this.logger = logger;
        this.musicPlayer = musicPlayer;
        this.statePath = statePath;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogDebug("AirPlay receiver watching {StatePath}", statePath);
        while (!stoppingToken.IsCancellationRequested)
        {
            TimeSpan wait;
            try
            {
                wait = CheckState() ? ActivePollInterval : IdlePollInterval;
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Error reading AirPlay state file {StatePath}", statePath);
                wait = IdlePollInterval;
            }

            try
            {
                await Task.Delay(wait, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>Reads the state file once and reacts to a change; returns false when there is no regular state file.</summary>
    public bool CheckState()
    {
        var info = new FileInfo(statePath);
        if (!info.Exists || (info.Attributes & FileAttributes.Directory) != 0)
        {
            return false;
        }

        // Never open a FIFO: open() blocks until a writer appears. A FIFO (or an empty file) has length 0, and an
        // empty state means "not active" anyway, so only a non-empty regular file is ever opened.
        var content = string.Empty;
        if (info.Length > 0)
        {
            using var stream = new FileStream(statePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 1, FileOptions.None);
            var buffer = new byte[MaxStateBytes];
            var read = stream.Read(buffer, 0, buffer.Length);
            content = System.Text.Encoding.UTF8.GetString(buffer, 0, read);
        }

        var currentlyActive = content.Trim().Equals("ACTIVE", StringComparison.OrdinalIgnoreCase);
        if (currentlyActive && !airplayActive)
        {
            logger.LogInformation("AirPlay session started - stopping local playback");
            musicPlayer.Stop();
            airplayActive = true;
        }
        else if (!currentlyActive && airplayActive)
        {
            logger.LogInformation("AirPlay session ended");
            airplayActive = false;
        }

        return true;
    }
}
