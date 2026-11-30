using System.Diagnostics;
using HomeSpeaker.Server2.Services;
using HomeSpeaker.Server2.Tests.Photos;
using Microsoft.Extensions.Logging.Abstractions;

namespace HomeSpeaker.Server2.Tests;

public sealed class AirPlayReceiverServiceTests : IDisposable
{
    private readonly TempDirectory folder = new();
    private readonly RecordingMusicPlayer player = new();

    public void Dispose() => folder.Dispose();

    [Fact]
    public void NoStateFile_DoesNothing()
    {
        var service = create();

        Assert.False(service.CheckState());
        Assert.Equal(0, player.StopCount);
    }

    [Fact]
    public void SessionStarts_StopsLocalPlaybackOnce()
    {
        var service = create();
        File.WriteAllText(statePath, "ACTIVE\n");

        Assert.True(service.CheckState());
        Assert.True(service.CheckState());

        Assert.Equal(1, player.StopCount);
    }

    [Fact]
    public void SessionEndsAndStartsAgain_StopsAgain()
    {
        var service = create();
        File.WriteAllText(statePath, "ACTIVE");
        service.CheckState();
        File.WriteAllText(statePath, "IDLE");
        service.CheckState();
        File.WriteAllText(statePath, "ACTIVE");
        service.CheckState();

        Assert.Equal(2, player.StopCount);
    }

    [Fact]
    public async Task Fifo_IsNeverOpened()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        using var mkfifo = Process.Start("mkfifo", statePath);
        await mkfifo.WaitForExitAsync();
        var service = create();

        // Opening a FIFO with no writer blocks forever; CheckState must return at once.
        var check = Task.Run(service.CheckState);

        Assert.Same(check, await Task.WhenAny(check, Task.Delay(TimeSpan.FromSeconds(5))));
        Assert.Equal(0, player.StopCount);
    }

    private string statePath => Path.Combine(folder.Path, "state");

    private AirPlayReceiverService create() => new(NullLogger<AirPlayReceiverService>.Instance, player, statePath);
}
