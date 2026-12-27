namespace HomeSpeaker.Server2.Services.Loudness;

/// <summary>What the player launchers ask to even out loudness between songs and streams.</summary>
public interface IVolumeLeveler
{
    /// <summary>The gain in dB to play this file at, or null for none (off, not measured yet, or already at the target).</summary>
    double? SongGainDb(string? path);

    /// <summary>True when radio streams should go through VLC's volume normalizer.</summary>
    bool NormalizeStreams { get; }
}
