namespace HomeSpeaker.Server2.Services.Loudness;

/// <summary>Turns a measurement into the gain (dB) that brings a song to the common listening level.</summary>
public static class LoudnessGain
{
    /// <summary>The level every song is brought to; the usual streaming target, comfortable on a kitchen speaker.</summary>
    public const double TargetLufs = -16;

    /// <summary>The loudest a boosted song's true peak may reach, so a boost never clips.</summary>
    public const double PeakCeilingDb = -1;

    public const double MaxBoostDb = 12;
    public const double MaxCutDb = -18;

    /// <summary>Differences under this are left alone (not worth a filter).</summary>
    public const double MinAudibleDb = 0.3;

    /// <summary>ffmpeg reports silence as -70 LUFS; anything this quiet is silence or a failed measurement, never boosted.</summary>
    public const double SilenceLufs = -60;

    /// <summary>The gain in dB for a song, or null when it needs none or couldn't be measured.</summary>
    public static double? For(double? integratedLufs, double? truePeakDb)
    {
        if (integratedLufs is not { } lufs || !double.IsFinite(lufs) || lufs < SilenceLufs)
        {
            return null;
        }

        var gain = Math.Clamp(TargetLufs - lufs, MaxCutDb, MaxBoostDb);
        if (truePeakDb is { } peak && double.IsFinite(peak))
        {
            gain = Math.Min(gain, PeakCeilingDb - peak);
        }

        gain = Math.Round(gain, 1);
        return Math.Abs(gain) < MinAudibleDb ? null : gain;
    }
}
