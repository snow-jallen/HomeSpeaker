using HomeSpeaker.Server2.Player;

namespace HomeSpeaker.Server2.Tests.Player;

public sealed class SleepTimerTests : IDisposable
{
    private readonly TimerTimeProvider time = new();
    private readonly SleepTimer timer;
    private int expired;

    public SleepTimerTests() => timer = new SleepTimer(time, () => expired++);

    public void Dispose() => timer.Dispose();

    [Fact]
    public void Fires_AfterTheMinutes()
    {
        timer.Start(10);
        time.Advance(TimeSpan.FromMinutes(10) - TimeSpan.FromSeconds(1));
        Assert.Equal(0, expired);
        Assert.Equal(TimeSpan.FromSeconds(1), timer.Remaining);

        time.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(1, expired);
        Assert.False(timer.IsActive);
        Assert.Null(timer.Remaining);
    }

    [Fact]
    public void SetTwice_OnlyTheLatestFires()
    {
        timer.Start(10);
        timer.Start(20);

        time.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(0, expired);
        Assert.True(timer.IsActive);

        time.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(1, expired);
    }

    [Fact]
    public void SetTwiceThenCancel_NothingFires()
    {
        timer.Start(10);
        timer.Start(20);

        Assert.True(timer.Cancel());
        time.Advance(TimeSpan.FromHours(1));

        Assert.Equal(0, expired);
        Assert.False(timer.IsActive);
        Assert.Equal(0, time.PendingTimers);
    }

    [Fact]
    public void Cancel_WithoutATimer_ReturnsFalse() => Assert.False(timer.Cancel());

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(721)]
    public void Start_OutOfRange_Throws(int minutes)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => timer.Start(minutes));
        Assert.False(timer.IsActive);
    }
}
