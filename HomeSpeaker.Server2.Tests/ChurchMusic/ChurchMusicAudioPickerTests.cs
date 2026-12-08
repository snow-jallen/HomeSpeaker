using HomeSpeaker.Server2.Services.ChurchMusic;

namespace HomeSpeaker.Server2.Tests.ChurchMusic;

public sealed class ChurchMusicAudioPickerTests
{
    private static ChurchMusicTrack track(params string[] kinds) =>
        new("slug", "Title", null, kinds.Select(k => new ChurchMusicAudio(k, new Uri($"https://assets.churchofjesuschrist.org/{k}.mp3"), TimeSpan.Zero)).ToList());

    [Theory]
    [InlineData(ChurchMusicVersion.Singing, "AUDIO_VOCAL", "AUDIO_ACCOMPANIMENT", "AUDIO_VOCAL_CONGREGATION", "AUDIO_VOCAL")]
    [InlineData(ChurchMusicVersion.Singing, "AUDIO_VOCAL_CONGREGATION", "AUDIO_ACCOMPANIMENT", "AUDIO_VOCAL_CHILDREN", "AUDIO_VOCAL_CONGREGATION")]
    [InlineData(ChurchMusicVersion.Singing, "AUDIO_INSTRUMENTAL", "AUDIO_INSTRUMENTAL")]
    [InlineData(ChurchMusicVersion.Singing, "AUDIO_VOCAL_SOMETHING_NEW", "AUDIO_ACCOMPANIMENT", "AUDIO_VOCAL_SOMETHING_NEW")]
    [InlineData(ChurchMusicVersion.Accompaniment, "AUDIO_ACCOMPANIMENT", "AUDIO_VOCAL", "AUDIO_ACCOMPANIMENT_GUITAR", "AUDIO_ACCOMPANIMENT")]
    [InlineData(ChurchMusicVersion.Accompaniment, "AUDIO_ACCOMPANIMENT_GUITAR", "AUDIO_VOCAL", "AUDIO_ACCOMPANIMENT_GUITAR")]
    [InlineData(ChurchMusicVersion.Accompaniment, "AUDIO_INSTRUMENTAL", "AUDIO_INSTRUMENTAL")]
    public void Pick_TakesTheMostWantedRecording(ChurchMusicVersion version, string expected, params string[] kinds) =>
        Assert.Equal(expected, ChurchMusicAudioPicker.Pick(track(kinds), version)?.Kind);

    [Fact]
    public void Pick_NothingForTheVersion_IsNull()
    {
        Assert.Null(ChurchMusicAudioPicker.Pick(track("AUDIO_VOCAL"), ChurchMusicVersion.Accompaniment));
        Assert.Null(ChurchMusicAudioPicker.Pick(track("AUDIO_ACCOMPANIMENT"), ChurchMusicVersion.Singing));
        Assert.Null(ChurchMusicAudioPicker.Pick(track(), ChurchMusicVersion.Singing));
    }
}
