using HomeSpeaker.Server2.Services.BleTemperature;
using HomeSpeaker.Shared.Temperature;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace HomeSpeaker.Server2.Tests.BleTemperature;

public sealed class SensorReadingStoreTests
{
    private static readonly DateTimeOffset now = new(2026, 11, 15, 12, 0, 0, TimeSpan.Zero);

    private static SensorReadingStore create(ManualTimeProvider? clock = null, string? bluetoothRooms = null) =>
        new(
            new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            clock ?? new ManualTimeProvider(now),
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Temperature:BluetoothRooms"] = bluetoothRooms }).Build());

    private static SensorReading reading(int i, TimeSpan old) => new()
    {
        Mac = $"C9:38:30:34:00:{i:X2}",
        Name = "GVH5100_00" + i.ToString("X2", System.Globalization.CultureInfo.InvariantCulture),
        ObservedAt = now.UtcDateTime - old,
        Reporter = "kitchen",
    };

    [Fact]
    public void FullStore_NewSensorReplacesTheOneHeardLongestAgo()
    {
        var clock = new ManualTimeProvider(now);
        var store = create(clock);
        for (var i = 0; i < SensorReadingStore.MaxSensors; i++)
        {
            Assert.True(store.Record(reading(i, TimeSpan.FromMinutes(1))));
            clock.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.True(store.Record(reading(0, TimeSpan.Zero))); // sensor 0 is fresh again; sensor 1 is now the stalest
        Assert.True(store.Record(reading(200, TimeSpan.Zero)));

        Assert.Equal(SensorReadingStore.MaxSensors, store.All.Count);
        Assert.DoesNotContain(store.All, r => r.Mac == "C9:38:30:34:00:01");
        Assert.Contains(store.All, r => r.Mac == "C9:38:30:34:00:C8");
    }

    [Fact]
    public void FullStore_NeverEvictsAConfiguredSensor()
    {
        var clock = new ManualTimeProvider(now);
        var store = create(clock, "Kitchen: C9:38:30:34:00:00; Outside: c9:38:30:34:00:01");
        for (var i = 0; i < SensorReadingStore.MaxSensors; i++)
        {
            store.Record(reading(i, TimeSpan.FromMinutes(1)));
            clock.Advance(TimeSpan.FromSeconds(1));
        }

        // Forged sensors flood in; the configured ones (heard first, so stalest) stay.
        for (var i = 100; i < 100 + (2 * SensorReadingStore.MaxSensors); i++)
        {
            Assert.True(store.Record(reading(i, TimeSpan.Zero)));
            clock.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.Contains(store.All, r => r.Mac == "C9:38:30:34:00:00");
        Assert.Contains(store.All, r => r.Mac == "C9:38:30:34:00:01");
        Assert.Equal(SensorReadingStore.MaxSensors, store.All.Count);
    }

    [Fact]
    public void FullStore_OfConfiguredSensors_RefusesNewOnes()
    {
        var rooms = string.Join("; ", Enumerable.Range(0, SensorReadingStore.MaxSensors).Select(i => $"Room{i}: C9:38:30:34:00:{i:X2}"));
        var store = create(bluetoothRooms: rooms);
        for (var i = 0; i < SensorReadingStore.MaxSensors; i++)
        {
            store.Record(reading(i, TimeSpan.FromMinutes(1)));
        }

        Assert.False(store.Record(reading(200, TimeSpan.Zero)));
        Assert.True(store.Record(reading(0, TimeSpan.Zero)));
    }

    [Fact]
    public void SensorsSilentForAWeek_AreForgotten()
    {
        var store = create();
        store.Record(reading(1, TimeSpan.FromDays(8)));
        store.Record(reading(2, TimeSpan.FromMinutes(1)));

        Assert.Equal(["C9:38:30:34:00:02"], store.All.Select(r => r.Mac));
    }
}
