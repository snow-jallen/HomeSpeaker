using HomeSpeaker.Server2.Data;
using HomeSpeaker.Server2.Settings;
using HomeSpeaker.Shared.Temperature;
using Microsoft.EntityFrameworkCore;

namespace HomeSpeaker.Server2.Services.BleTemperature;

/// <summary>
/// The best current reading of every Bluetooth sensor this speaker knows about: its own scans and, on the hub, what
/// the other speakers send. <see cref="SensorReadingMerge"/> decides between two readings of one sensor. The scan
/// worker saves changed readings to the database each cycle and loads them at startup.
/// </summary>
public sealed class SensorReadingStore
{
    /// <summary>
    /// More sensors than any household has; the readings endpoint is open, so the store is bounded. When it is full, a new
    /// sensor replaces the one heard least recently that isn't in <c>Temperature:BluetoothRooms</c>, so forged addresses
    /// can't lock the household's own sensors out.
    /// </summary>
    public const int MaxSensors = 64;

    /// <summary>A sensor not heard for this long is forgotten.</summary>
    public static readonly TimeSpan ForgetAfter = TimeSpan.FromDays(7);

    private readonly IServiceScopeFactory scopeFactory;
    private readonly TimeProvider timeProvider;
    private readonly IConfiguration? configuration;
    private readonly Lock gate = new();
    private readonly Dictionary<string, SensorReading> readings = new(StringComparer.OrdinalIgnoreCase);

    // When this speaker last took a reading for each sensor, by its own clock (a sender's ObservedAt can't be trusted).
    private readonly Dictionary<string, DateTimeOffset> heardAt = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> changed = new(StringComparer.OrdinalIgnoreCase);

    // Sensors dropped to make room, whose saved rows go at the next save.
    private readonly HashSet<string> forgotten = new(StringComparer.OrdinalIgnoreCase);

    public SensorReadingStore(IServiceScopeFactory scopeFactory, TimeProvider timeProvider, IConfiguration? configuration = null)
    {
        this.scopeFactory = scopeFactory;
        this.timeProvider = timeProvider;
        this.configuration = configuration;
    }

    private DateTime ForgetBefore => timeProvider.GetUtcNow().UtcDateTime - ForgetAfter;

    public IReadOnlyCollection<SensorReading> All
    {
        get
        {
            lock (gate)
            {
                var cutoff = ForgetBefore;
                return [.. readings.Values.Where(r => r.ObservedAt >= cutoff).OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)];
            }
        }
    }

    /// <summary>
    /// Keeps <paramref name="reading"/> if it beats the current one for its sensor; true when it did. A week-old reading is
    /// refused, and so is a new sensor once <see cref="MaxSensors"/> are known and every one of them is a configured room's.
    /// </summary>
    public bool Record(SensorReading reading)
    {
        ArgumentNullException.ThrowIfNull(reading);
        reading = reading with { Mac = reading.Mac.ToUpperInvariant() };
        var cutoff = ForgetBefore;
        if (reading.ObservedAt < cutoff)
        {
            return false;
        }

        lock (gate)
        {
            readings.TryGetValue(reading.Mac, out var current);
            if (current is null && readings.Count >= MaxSensors)
            {
                foreach (var old in readings.Values.Where(r => r.ObservedAt < cutoff).Select(r => r.Mac).ToList())
                {
                    forget(old);
                }

                if (readings.Count >= MaxSensors && !evictLeastRecentlyHeard())
                {
                    return false;
                }
            }

            if (!SensorReadingMerge.Prefers(current, reading))
            {
                return false;
            }

            readings[reading.Mac] = reading;
            heardAt[reading.Mac] = timeProvider.GetUtcNow();
            changed.Add(reading.Mac);
            forgotten.Remove(reading.Mac);
            return true;
        }
    }

    // Makes room by dropping the unconfigured sensor this speaker heard from longest ago; false when all are configured.
    private bool evictLeastRecentlyHeard()
    {
        var configured = configuredMacs();
        var victim = readings.Keys
            .Where(mac => !configured.Contains(mac))
            .OrderBy(mac => heardAt.TryGetValue(mac, out var at) ? at : DateTimeOffset.MinValue)
            .FirstOrDefault();
        if (victim is null)
        {
            return false;
        }

        forget(victim);
        return true;
    }

    private void forget(string mac)
    {
        readings.Remove(mac);
        heardAt.Remove(mac);
        changed.Remove(mac);
        forgotten.Add(mac);
    }

    private HashSet<string> configuredMacs()
    {
        var macs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (configuration is not null)
        {
            foreach (var room in TemperatureRoomConfig.Parse(configuration[SettingKeys.TemperatureBluetoothRooms]))
            {
                macs.UnionWith(room.Patterns.Select(p => p.Trim()));
            }
        }

        return macs;
    }

    /// <summary>Adds the saved readings, keeping any newer one already heard.</summary>
    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<MusicContext>();
        var saved = await context.BluetoothSensorReadings.AsNoTracking().ToListAsync(cancellationToken);
        var cutoff = ForgetBefore;
        lock (gate)
        {
            foreach (var entity in saved.Where(e => DateTime.SpecifyKind(e.ObservedAt, DateTimeKind.Utc) >= cutoff).OrderByDescending(e => e.ObservedAt).Take(MaxSensors))
            {
                var reading = new SensorReading
                {
                    Mac = entity.Mac,
                    Name = entity.Name,
                    TemperatureC = entity.TemperatureC,
                    Humidity = entity.Humidity,
                    BatteryPercent = entity.BatteryPercent,
                    Rssi = entity.Rssi,
                    ObservedAt = DateTime.SpecifyKind(entity.ObservedAt, DateTimeKind.Utc),
                    Reporter = entity.Reporter,
                };
                if (!readings.TryGetValue(reading.Mac, out var current) || current.ObservedAt < reading.ObservedAt)
                {
                    readings[reading.Mac] = reading;
                    heardAt.TryAdd(reading.Mac, new DateTimeOffset(reading.ObservedAt, TimeSpan.Zero));
                }
            }
        }
    }

    /// <summary>Writes the readings that changed since the last save.</summary>
    public async Task SaveAsync(CancellationToken cancellationToken)
    {
        List<SensorReading> toSave;
        List<string> toDelete;
        lock (gate)
        {
            toSave = [.. changed.Where(readings.ContainsKey).Select(mac => readings[mac])];
            changed.Clear();
            toDelete = [.. forgotten];
            forgotten.Clear();
        }

        if (toSave.Count == 0 && toDelete.Count == 0)
        {
            return;
        }

        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<MusicContext>();
            var macs = toSave.Select(r => r.Mac).ToList();
            var existing = await context.BluetoothSensorReadings.Where(e => macs.Contains(e.Mac) || toDelete.Contains(e.Mac)).ToDictionaryAsync(e => e.Mac, cancellationToken);
            foreach (var mac in toDelete)
            {
                if (existing.Remove(mac, out var stale))
                {
                    context.BluetoothSensorReadings.Remove(stale);
                }
            }

            foreach (var reading in toSave)
            {
                if (!existing.TryGetValue(reading.Mac, out var entity))
                {
                    entity = new BluetoothSensorReadingEntity { Mac = reading.Mac };
                    context.BluetoothSensorReadings.Add(entity);
                }

                entity.Name = reading.Name;
                entity.TemperatureC = reading.TemperatureC;
                entity.Humidity = reading.Humidity;
                entity.BatteryPercent = reading.BatteryPercent;
                entity.Rssi = reading.Rssi;
                entity.ObservedAt = reading.ObservedAt;
                entity.Reporter = reading.Reporter;
            }

            await context.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            // Try again next time.
            lock (gate)
            {
                foreach (var reading in toSave)
                {
                    changed.Add(reading.Mac);
                }

                foreach (var mac in toDelete.Where(m => !readings.ContainsKey(m)))
                {
                    forgotten.Add(mac);
                }
            }

            throw;
        }
    }
}
