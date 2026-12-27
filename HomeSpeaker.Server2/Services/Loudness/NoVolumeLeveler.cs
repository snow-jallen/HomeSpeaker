namespace HomeSpeaker.Server2.Services.Loudness;

/// <summary>Leaves every song and stream as it is.</summary>
public sealed class NoVolumeLeveler : IVolumeLeveler
{
    public static NoVolumeLeveler Instance { get; } = new();

    public double? SongGainDb(string? path) => null;

    public bool NormalizeStreams => false;
}
