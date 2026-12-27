namespace HomeSpeaker.Server2.Data;

/// <summary>
/// What ffmpeg measured for one file: integrated loudness and true peak, with the size and last-write time
/// it was measured at (a changed file is measured again). Both numbers are null when the file has no
/// measurable audio, so it isn't retried until it changes.
/// </summary>
public class SongLoudness
{
    public int Id { get; set; }
    public string Path { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public DateTime LastWriteUtc { get; set; }
    public double? IntegratedLufs { get; set; }
    public double? TruePeakDb { get; set; }
    public DateTime MeasuredUtc { get; set; }
}
