using HomeSpeaker.Server2.Data;
using Microsoft.EntityFrameworkCore;

namespace HomeSpeaker.Server2.Services.Loudness;

/// <summary>
/// Measures every song's loudness once, in the background, so <see cref="VolumeLeveler"/> can give each
/// song the gain that brings it to <see cref="LoudnessGain.TargetLufs"/>. Songs are measured one at a time
/// (a Pi has few cores and may be playing), a changed file (size or last-write time) is measured again, and
/// a pass only runs when the library has changed since the last complete one. Nothing is written to the
/// music files.
/// </summary>
public sealed class LoudnessWorker : BackgroundService
{
    private static readonly TimeSpan firstRunDelay = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan checkInterval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan betweenFiles = TimeSpan.FromMilliseconds(250);

    private readonly IDbContextFactory<MusicContext> dbFactory;
    private readonly Mp3Library library;
    private readonly VolumeLeveler leveler;
    private readonly ILoudnessMeter meter;
    private readonly IConfiguration config;
    private readonly TimeProvider timeProvider;
    private readonly ILogger<LoudnessWorker> logger;

    public LoudnessWorker(
        IDbContextFactory<MusicContext> dbFactory,
        Mp3Library library,
        VolumeLeveler leveler,
        ILoudnessMeter meter,
        IConfiguration config,
        TimeProvider timeProvider,
        ILogger<LoudnessWorker> logger)
    {
        this.dbFactory = dbFactory;
        this.library = library;
        this.leveler = leveler;
        this.meter = meter;
        this.config = config;
        this.timeProvider = timeProvider;
        this.logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(firstRunDelay, timeProvider, stoppingToken);
            await loadAsync(stoppingToken);
            await library.StartLoading().WaitAsync(stoppingToken);

            long? completedGeneration = null;
            while (!stoppingToken.IsCancellationRequested)
            {
                var generation = library.Generation;
                if (config.GetValue(ConfigKeys.NormalizeVolume, true) && completedGeneration != generation)
                {
                    if (await measureMissingAsync(stoppingToken))
                    {
                        completedGeneration = generation;
                    }
                }

                await Task.Delay(checkInterval, timeProvider, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task loadAsync(CancellationToken cancellationToken)
    {
        try
        {
            await leveler.LoadAsync(dbFactory, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Couldn't load the saved song loudness");
        }
    }

    /// <summary>One pass over the library. Returns true when it finished (nothing was left to retry).</summary>
    private async Task<bool> measureMissingAsync(CancellationToken cancellationToken)
    {
        try
        {
            var known = await loadKnownAsync(cancellationToken);
            var todo = new List<(string Path, long Size, DateTime LastWriteUtc)>();
            foreach (var path in library.Songs.Select(song => song.Path).OfType<string>().Distinct(StringComparer.Ordinal))
            {
                var info = new FileInfo(path);
                if (!info.Exists)
                {
                    continue;
                }

                if (known.TryGetValue(path, out var row) && row.SizeBytes == info.Length && row.LastWriteUtc == info.LastWriteTimeUtc)
                {
                    continue;
                }

                todo.Add((path, info.Length, info.LastWriteTimeUtc));
            }

            if (todo.Count == 0)
            {
                return true;
            }

            logger.LogInformation("Measuring the loudness of {Count} songs in the background", todo.Count);
            var failed = 0;
            foreach (var (path, size, lastWrite) in todo)
            {
                if (!config.GetValue(ConfigKeys.NormalizeVolume, true))
                {
                    return false;
                }

                var reading = await meter.MeasureAsync(path, cancellationToken);
                if (reading is null)
                {
                    failed++;
                    continue;
                }

                await saveAsync(path, size, lastWrite, reading.Value, cancellationToken);
                leveler.Set(path, reading.Value);
                await Task.Delay(betweenFiles, timeProvider, cancellationToken);
            }

            logger.LogInformation("Measured {Done} songs ({Failed} failed and will be retried)", todo.Count - failed, failed);
            return failed == 0;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Couldn't measure song loudness this pass");
            return false;
        }
    }

    private async Task<Dictionary<string, SongLoudness>> loadKnownAsync(CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        return await db.SongLoudness.AsNoTracking().ToDictionaryAsync(row => row.Path, StringComparer.Ordinal, cancellationToken);
    }

    private async Task saveAsync(string path, long size, DateTime lastWriteUtc, LoudnessReading reading, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var row = await db.SongLoudness.FirstOrDefaultAsync(r => r.Path == path, cancellationToken);
        if (row is null)
        {
            row = new SongLoudness { Path = path };
            db.SongLoudness.Add(row);
        }

        row.SizeBytes = size;
        row.LastWriteUtc = lastWriteUtc;
        row.IntegratedLufs = reading.IntegratedLufs;
        row.TruePeakDb = reading.TruePeakDb;
        row.MeasuredUtc = timeProvider.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(cancellationToken);
    }
}
