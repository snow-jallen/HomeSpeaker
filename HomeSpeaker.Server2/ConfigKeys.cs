namespace HomeSpeaker.Server2;

public static class ConfigKeys
{
    public const string MediaFolder = "MediaFolder";
    public const string FFMpegLocation = "FFMpegLocation";

    /// <summary>On by default; <c>false</c> plays every song and stream as recorded. Read on every song start, so no restart.</summary>
    public const string NormalizeVolume = "Playback:NormalizeVolume";
}
