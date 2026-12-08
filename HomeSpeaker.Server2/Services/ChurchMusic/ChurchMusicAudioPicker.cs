namespace HomeSpeaker.Server2.Services.ChurchMusic;

/// <summary>Picks the recording of a track to save for a <see cref="ChurchMusicVersion"/>.</summary>
public static class ChurchMusicAudioPicker
{
    // Most-wanted first. An instrumental piece has only AUDIO_INSTRUMENTAL, which serves both versions.
    private static readonly string[] singing =
        ["AUDIO_VOCAL", "AUDIO_VOCAL_CONGREGATION", "AUDIO_VOCAL_CHOIR", "AUDIO_VOCAL_YOUTH", "AUDIO_VOCAL_CHILDREN", "AUDIO_INSTRUMENTAL"];

    private static readonly string[] accompaniment =
        ["AUDIO_ACCOMPANIMENT", "AUDIO_ACCOMPANIMENT_GUITAR", "AUDIO_INSTRUMENTAL"];

    /// <summary>The recording to save, or null when the track has none for this version.</summary>
    public static ChurchMusicAudio? Pick(ChurchMusicTrack track, ChurchMusicVersion version)
    {
        ArgumentNullException.ThrowIfNull(track);
        var preferred = version == ChurchMusicVersion.Singing ? singing : accompaniment;
        foreach (var kind in preferred)
        {
            if (track.Audio.FirstOrDefault(a => string.Equals(a.Kind, kind, StringComparison.Ordinal)) is { } audio)
            {
                return audio;
            }
        }

        // A sung kind this list doesn't know yet (the API adds them now and then) still counts as singing.
        return version == ChurchMusicVersion.Singing
            ? track.Audio.FirstOrDefault(a => a.Kind.StartsWith("AUDIO_VOCAL", StringComparison.Ordinal))
            : null;
    }
}
