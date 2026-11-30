using HomeSpeaker.Server2.Services;
using HomeSpeaker.Shared;

namespace HomeSpeaker.Server2.Tests;

public sealed class PlayerStateServiceTests
{
    private static PlayerStatus playing(double elapsedSeconds) => new()
    {
        StillPlaying = true,
        Elapsed = TimeSpan.FromSeconds(elapsedSeconds),
        CurrentSong = new Song { SongId = 3, Name = "Song", Path = "/music/a.mp3" },
        PercentComplete = 0.1234567m,
    };

    [Fact]
    public void UpdateStatus_SameStatusAgain_DoesNotRaise()
    {
        var state = new PlayerStateService();
        var raised = 0;
        state.StateChanged += () => raised++;

        state.UpdateStatus(playing(12.2));
        state.UpdateStatus(playing(12.7));

        Assert.Equal(1, raised);
    }

    [Fact]
    public void UpdateStatus_ProgressMovesOn_Raises()
    {
        var state = new PlayerStateService();
        var raised = 0;
        state.StateChanged += () => raised++;

        state.UpdateStatus(playing(12));
        state.UpdateStatus(playing(17));

        Assert.Equal(2, raised);
    }

    [Fact]
    public void UpdateRepeatModeAndVolume_Unchanged_DoNotRaise()
    {
        var state = new PlayerStateService();
        var raised = 0;
        state.StateChanged += () => raised++;

        state.UpdateRepeatMode(false);
        state.UpdateVolume(50);

        Assert.Equal(0, raised);
    }

    [Fact]
    public void UpdateQueue_RaisesOnlyWhenSongsOrOrderChange()
    {
        var state = new PlayerStateService();
        var raised = 0;
        state.QueueChanged += () => raised++;
        var a = new Song { SongId = 1, Name = "A", Path = "/a.mp3" };
        var b = new Song { SongId = 2, Name = "B", Path = "/b.mp3" };

        state.UpdateQueue([a, b]);
        state.UpdateQueue([a, b]);
        state.UpdateQueue([b, a]);

        Assert.Equal(2, raised);
        Assert.Equal("B", state.UpNext?.Name);
        Assert.Equal(2, state.QueueCount);
    }

    [Fact]
    public void Raise_ADisposedSubscriber_DoesNotStopTheOthers()
    {
        var state = new PlayerStateService();
        var reached = false;
        state.StateChanged += () => throw new ObjectDisposedException("circuit");
        state.StateChanged += () => reached = true;

        state.UpdateVolume(70);

        Assert.True(reached);
    }

    [Fact]
    public void HasListeners_FollowsSubscriptions()
    {
        var state = new PlayerStateService();
        Action handler = () => { };

        state.QueueChanged += handler;
        Assert.True(state.HasListeners);

        state.QueueChanged -= handler;
        Assert.False(state.HasListeners);
    }
}
