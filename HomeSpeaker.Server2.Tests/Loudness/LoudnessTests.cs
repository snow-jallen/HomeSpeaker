using HomeSpeaker.Server2.Player;
using HomeSpeaker.Server2.Services.Loudness;
using Microsoft.Extensions.Configuration;

namespace HomeSpeaker.Server2.Tests.Loudness;

public sealed class LoudnessTests
{
    // Captured from `ffmpeg -nostats -hide_banner -i x -af ebur128=peak=true -f null -` (a 440 Hz tone).
    private const string ToneOutput = """
        [Parsed_ebur128_0 @ 0x7f0418003100] t: 2.9   TARGET:-23 LUFS    M: -21.8 S: -21.8     I: -21.8 LUFS       LRA:  0.0 LU  FTPK: -18.1 -18.1 dBFS  TPK: -18.1 -18.1 dBFS
        [Parsed_ebur128_0 @ 0x7f0418003100] Summary:

          Integrated loudness:
            I:         -21.8 LUFS
            Threshold: -31.8 LUFS

          Loudness range:
            LRA:        20.0 LU
            Threshold: -41.8 LUFS
            LRA low:   -41.8 LUFS
            LRA high:  -21.8 LUFS

          True peak:
            Peak:      -18.1 dBFS
        size=N/A time=00:00:03.00 bitrate=N/A speed= 334x
        """;

    [Fact]
    public void ParserReadsIntegratedLoudnessAndTruePeak()
    {
        var reading = EbuR128Parser.Parse(ToneOutput);

        Assert.Equal(-21.8, reading.IntegratedLufs);
        Assert.Equal(-18.1, reading.TruePeakDb);
    }

    [Fact]
    public void ParserIgnoresRunningValuesBeforeTheSummary()
    {
        // The per-frame lines also contain "I: -21.8 LUFS"; with no Summary block nothing may be read.
        var reading = EbuR128Parser.Parse("[Parsed_ebur128_0 @ 0x1] t: 2.9 M: -21.8 S: -21.8     I: -21.8 LUFS");

        Assert.Null(reading.IntegratedLufs);
        Assert.Null(reading.TruePeakDb);
    }

    [Fact]
    public void ParserTreatsInfinitePeakAsUnmeasured()
    {
        var reading = EbuR128Parser.Parse("Summary:\n  Integrated loudness:\n    I:         -70.0 LUFS\n  True peak:\n    Peak:       -inf dBFS");

        Assert.Equal(-70.0, reading.IntegratedLufs);
        Assert.Null(reading.TruePeakDb);
    }

    [Theory]
    [InlineData(-24.0, -12.0, 8.0)]  // quiet song is boosted to the target
    [InlineData(-24.0, -6.0, 5.0)]   // same loudness but a hotter peak: only 5 dB of room
    [InlineData(-10.0, -0.5, -6.0)]  // loud song is turned down
    [InlineData(-16.1, -3.0, null)]  // already on target: no filter
    [InlineData(-30.0, -3.0, 2.0)]   // would boost 14 dB, but the true peak only has 2 dB of room before -1
    [InlineData(-45.0, -30.0, 12.0)] // boost is capped at +12
    [InlineData(-5.0, 0.0, -11.0)]
    [InlineData(-70.0, null, null)]  // silence is never boosted
    [InlineData(null, null, null)]   // not measurable
    public void GainBringsSongsToTheTargetWithoutClipping(double? lufs, double? peak, double? expected)
    {
        Assert.Equal(expected, LoudnessGain.For(lufs, peak));
    }

    [Fact]
    public void GainNeverPushesThePeakPastTheCeiling()
    {
        for (var lufs = -50.0; lufs <= -5.0; lufs += 0.7)
        {
            for (var peak = -25.0; peak <= 0.0; peak += 0.9)
            {
                var gain = LoudnessGain.For(lufs, peak);
                Assert.True(gain is null || peak + gain <= LoudnessGain.PeakCeilingDb + 0.05, $"{lufs} LUFS, {peak} dBFS, gain {gain}");
            }
        }
    }

    [Fact]
    public void SongArgumentsAddTheGainEffectAfterTheFile()
    {
        Assert.Equal(["/music/a.mp3", "gain", "-6.5"], LinuxPlaybackLauncher.SongArguments("/music/a.mp3", -6.5));
        Assert.Equal(["/music/a.mp3", "gain", "8.0"], LinuxPlaybackLauncher.SongArguments("/music/a.mp3", 8));
        Assert.Equal(["/music/a.mp3"], LinuxPlaybackLauncher.SongArguments("/music/a.mp3", null));
    }

    [Fact]
    public void StreamArgumentsAddVlcNormalizerOnlyWhenAsked()
    {
        Assert.Equal(
            ["--play-and-exit", "--http-reconnect", "--aout=alsa", "--alsa-audio-device=hw:2", "--audio-filter=normvol", "http://radio/x"],
            LinuxPlaybackLauncher.StreamArguments("http://radio/x", "2", normalize: true));
        Assert.Equal(
            ["--play-and-exit", "--http-reconnect", "http://radio/x"],
            LinuxPlaybackLauncher.StreamArguments("http://radio/x", null, normalize: false));
    }

    [Fact]
    public void LevelerGivesMeasuredSongsTheirGainAndHonoursTheSetting()
    {
        var settings = new Dictionary<string, string?>();
        var leveler = new VolumeLeveler(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
        leveler.Set("/music/quiet.mp3", new LoudnessReading(-24, -12));
        leveler.Set("/music/fine.mp3", new LoudnessReading(-16, -3));

        Assert.Equal(8.0, leveler.SongGainDb("/music/quiet.mp3"));
        Assert.Null(leveler.SongGainDb("/music/fine.mp3"));
        Assert.Null(leveler.SongGainDb("/music/unmeasured.mp3"));
        Assert.True(leveler.NormalizeStreams);

        var off = new VolumeLeveler(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [ConfigKeys.NormalizeVolume] = "false" }).Build());
        off.Set("/music/quiet.mp3", new LoudnessReading(-24, -12));
        Assert.Null(off.SongGainDb("/music/quiet.mp3"));
        Assert.False(off.NormalizeStreams);
    }

    [Fact]
    public void LevelerDropsTheGainWhenAFileIsMeasuredAgainAndNeedsNone()
    {
        var leveler = new VolumeLeveler(new ConfigurationBuilder().Build());
        leveler.Set("/music/a.mp3", new LoudnessReading(-24, -12));
        leveler.Set("/music/a.mp3", new LoudnessReading(-16, -6));

        Assert.Null(leveler.SongGainDb("/music/a.mp3"));
    }
}
