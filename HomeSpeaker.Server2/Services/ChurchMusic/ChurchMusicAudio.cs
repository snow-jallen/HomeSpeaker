namespace HomeSpeaker.Server2.Services.ChurchMusic;

/// <summary>One recording of a song: <see cref="Kind"/> is the API's asset type (AUDIO_VOCAL, AUDIO_ACCOMPANIMENT, ...).</summary>
public sealed record ChurchMusicAudio(string Kind, Uri Url, TimeSpan Duration)
{
    /// <summary>True for an MP3 that can be saved as is; anything else (the new hymnbook's m4a files) is converted with ffmpeg.</summary>
    public bool IsMp3 => Url.AbsolutePath.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase);
}
