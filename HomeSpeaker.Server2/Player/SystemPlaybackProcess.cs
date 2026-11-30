using System.Diagnostics;

namespace HomeSpeaker.Server2.Player;

/// <summary>
/// A real OS process behind <see cref="IPlaybackProcess"/>. The exit handler is attached (with
/// <see cref="Process.EnableRaisingEvents"/>) before the process starts, so one that fails instantly is
/// still reported; after <see cref="Kill"/> it is not reported at all.
/// </summary>
public sealed class SystemPlaybackProcess : IPlaybackProcess
{
    private static readonly TimeSpan killWait = TimeSpan.FromSeconds(5);

    private readonly Process process;
    private readonly Action<int> onExited;
    private readonly ILogger logger;
    private int killed;

    private SystemPlaybackProcess(Process process, Action<int> onExited, ILogger logger)
    {
        this.process = process;
        this.onExited = onExited;
        this.logger = logger;
    }

    /// <summary>Starts <paramref name="startInfo"/>; <paramref name="onOutputLine"/> gets stdout and stderr lines when they are redirected.</summary>
    public static SystemPlaybackProcess Start(ProcessStartInfo startInfo, Action<string>? onOutputLine, Action<int> onExited, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        ArgumentNullException.ThrowIfNull(onExited);
        ArgumentNullException.ThrowIfNull(logger);

        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        var wrapper = new SystemPlaybackProcess(process, onExited, logger);
        process.Exited += wrapper.handleExited;
        if (onOutputLine is not null)
        {
            process.OutputDataReceived += (_, e) => forward(e.Data, onOutputLine);
            process.ErrorDataReceived += (_, e) => forward(e.Data, onOutputLine);
        }

        try
        {
            process.Start();
        }
        catch
        {
            process.Exited -= wrapper.handleExited;
            process.Dispose();
            throw;
        }

        if (startInfo.RedirectStandardOutput)
        {
            process.BeginOutputReadLine();
        }

        if (startInfo.RedirectStandardError)
        {
            process.BeginErrorReadLine();
        }

        return wrapper;
    }

    public void Kill()
    {
        if (Interlocked.Exchange(ref killed, 1) == 1)
        {
            return;
        }

        process.Exited -= handleExited;
        try
        {
            if (!process.HasExited)
            {
                process.Kill();
                process.WaitForExit(killWait);
            }
        }
        catch (InvalidOperationException)
        {
            // Already gone.
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            logger.LogWarning(ex, "Couldn't kill player process");
        }
    }

    public void Dispose() => process.Dispose();

    private static void forward(string? line, Action<string> onOutputLine)
    {
        if (line is not null)
        {
            onOutputLine(line);
        }
    }

    private void handleExited(object? sender, EventArgs e)
    {
        if (Volatile.Read(ref killed) == 1)
        {
            return;
        }

        int exitCode;
        try
        {
            exitCode = process.ExitCode;
        }
        catch (InvalidOperationException)
        {
            exitCode = -1;
        }

        onExited(exitCode);
    }
}
