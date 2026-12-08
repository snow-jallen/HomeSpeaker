using HomeSpeaker.Server2.Services.ChurchMusic;

namespace HomeSpeaker.Server2.Tests.ChurchMusic;

public sealed class ChurchMusicTrackParserTests
{
    [Fact]
    public void Parse_ReadsSongs_KeepingOnlyChurchHostedAudio()
    {
        var page = ChurchMusicTrackParser.Parse("""
            {"data":[
              {"title":"A Child’s Prayer","slug":"a-childs-prayer-2024",
               "artists":[{"personName":"Brandon Pak"},{"personName":" Emma Nissen "}],
               "assets":[
                 {"assetType":"AUDIO_ACCOMPANIMENT","distributionUrl":"https://assets.churchofjesuschrist.org/hg/a_childs_prayer_2024.mp3","duration":211000},
                 {"assetType":"AUDIO_VOCAL","distributionUrl":"https://assets.churchofjesuschrist.org/v7/a_childs_prayer_2024.mp3","duration":211000},
                 {"assetType":"PDF","distributionUrl":"https://assets.churchofjesuschrist.org/x.pdf"},
                 {"assetType":"AUDIO_VOCAL_YOUTH","distributionUrl":"https://cdn.example.com/stolen.mp3"},
                 {"assetType":"AUDIO_VOCAL_CHOIR","distributionUrl":"http://assets.churchofjesuschrist.org/plain-http.mp3"}
               ]},
              {"title":"Sheet music only","slug":"sheet-only","artists":[],"assets":[]},
              {"title":"","slug":"no-title"},
              {"title":"No slug"}
            ],"limit":500,"offset":0,"total":7}
            """);

        Assert.Equal(7, page.Total);
        Assert.Equal(["a-childs-prayer-2024", "sheet-only"], page.Tracks.Select(t => t.Slug));
        var first = page.Tracks[0];
        Assert.Equal("A Child’s Prayer", first.Title);
        Assert.Equal("Brandon Pak, Emma Nissen", first.Artists);
        Assert.Equal(["AUDIO_ACCOMPANIMENT", "AUDIO_VOCAL"], first.Audio.Select(a => a.Kind));
        Assert.Equal(TimeSpan.FromSeconds(211), first.Audio[1].Duration);
        Assert.True(first.Audio[1].IsMp3);
        Assert.Null(page.Tracks[1].Artists);
        Assert.Empty(page.Tracks[1].Audio);
    }

    [Fact]
    public void Parse_AnswerWithoutSongList_Throws() =>
        Assert.Throws<FormatException>(() => ChurchMusicTrackParser.Parse("""{"error":"nope"}"""));
}
