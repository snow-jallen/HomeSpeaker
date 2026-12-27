namespace HomeSpeaker.Server2.Services.Loudness;

public interface ILoudnessMeter
{
    /// <summary>Measures a file, or returns null when the measurement itself failed (so it is tried again next pass).</summary>
    Task<LoudnessReading?> MeasureAsync(string path, CancellationToken cancellationToken);
}
