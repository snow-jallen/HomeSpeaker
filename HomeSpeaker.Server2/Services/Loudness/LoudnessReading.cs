namespace HomeSpeaker.Server2.Services.Loudness;

/// <summary>An ffmpeg <c>ebur128</c> result; both values are null for silence or a file with no audio.</summary>
public readonly record struct LoudnessReading(double? IntegratedLufs, double? TruePeakDb);
