using System.Collections.Concurrent;
using HomeSpeaker.Server2.Data;
using Microsoft.EntityFrameworkCore;

namespace HomeSpeaker.Server2.Services.Loudness;

/// <summary>
/// The singleton the launchers read: a path-to-gain map kept in memory (loaded from <c>SongLoudness</c> at
/// start, updated by <see cref="LoudnessWorker"/>), so starting a song never waits on the database.
/// <c>Playback:NormalizeVolume</c> is read on every call, so turning it off applies to the next song.
/// </summary>
public sealed class VolumeLeveler : IVolumeLeveler
{
    private readonly ConcurrentDictionary<string, double> gains = new(StringComparer.Ordinal);
    private readonly IConfiguration config;

    public VolumeLeveler(IConfiguration config)
    {
        this.config = config;
    }

    public bool NormalizeStreams => isEnabled();

    private bool isEnabled() => config.GetValue(ConfigKeys.NormalizeVolume, true);

    public double? SongGainDb(string? path)
    {
        if (!isEnabled() || path is null)
        {
            return null;
        }

        return gains.TryGetValue(path, out var gain) ? gain : null;
    }

    /// <summary>Records a measurement; a song that needs no gain is removed.</summary>
    public void Set(string path, LoudnessReading reading)
    {
        if (LoudnessGain.For(reading.IntegratedLufs, reading.TruePeakDb) is { } gain)
        {
            gains[path] = gain;
        }
        else
        {
            gains.TryRemove(path, out _);
        }
    }

    public void Forget(string path) => gains.TryRemove(path, out _);

    public async Task LoadAsync(IDbContextFactory<MusicContext> dbFactory, CancellationToken cancellationToken)
    {
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
        var rows = await db.SongLoudness
            .AsNoTracking()
            .Select(row => new { row.Path, row.IntegratedLufs, row.TruePeakDb })
            .ToListAsync(cancellationToken);
        foreach (var row in rows)
        {
            Set(row.Path, new LoudnessReading(row.IntegratedLufs, row.TruePeakDb));
        }
    }
}
