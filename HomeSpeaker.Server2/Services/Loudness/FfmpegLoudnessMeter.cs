using CliWrap;
using CliWrap.Buffered;

namespace HomeSpeaker.Server2.Services.Loudness;

/// <summary>Measures a file with <c>ffmpeg -af ebur128=peak=true</c>, one decode on one thread so playback isn't starved.</summary>
public sealed class FfmpegLoudnessMeter : ILoudnessMeter
{
    private static readonly TimeSpan timeout = TimeSpan.FromMinutes(5);

    private readonly IConfiguration config;
    private readonly ILogger<FfmpegLoudnessMeter> logger;

    public FfmpegLoudnessMeter(IConfiguration config, ILogger<FfmpegLoudnessMeter> logger)
    {
        this.config = config;
        this.logger = logger;
    }

    public async Task<LoudnessReading?> MeasureAsync(string path, CancellationToken cancellationToken)
    {
        var ffmpeg = config[ConfigKeys.FFMpegLocation];
        if (string.IsNullOrWhiteSpace(ffmpeg))
        {
            ffmpeg = "ffmpeg";
        }

        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);
        try
        {
            var result = await Cli.Wrap(ffmpeg)
                .WithArguments(["-nostdin", "-nostats", "-hide_banner", "-threads", "1", "-i", path, "-vn", "-af", "ebur128=peak=true", "-f", "null", "-"])
                .WithValidation(CommandResultValidation.None)
                .ExecuteBufferedAsync(timeoutSource.Token);
            if (result.ExitCode != 0)
            {
                logger.LogDebug("ffmpeg couldn't measure {Path} (exit {Code})", path, result.ExitCode);
                return null;
            }

            return EbuR128Parser.Parse(result.StandardError);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Measuring {Path} took over {Minutes} minutes; skipping it this pass", path, timeout.TotalMinutes);
            return null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            logger.LogWarning(ex, "Couldn't run ffmpeg to measure {Path}", path);
            return null;
        }
    }
}
