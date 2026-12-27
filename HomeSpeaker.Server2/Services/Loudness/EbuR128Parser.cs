using System.Globalization;
using System.Text.RegularExpressions;

namespace HomeSpeaker.Server2.Services.Loudness;

/// <summary>Reads the summary block <c>ffmpeg -af ebur128=peak=true</c> prints to stderr when it finishes.</summary>
public static partial class EbuR128Parser
{
    public static LoudnessReading Parse(string ffmpegOutput)
    {
        ArgumentNullException.ThrowIfNull(ffmpegOutput);

        // Only the final "Summary:" block counts; the per-frame lines above it are running values.
        var summaryAt = ffmpegOutput.LastIndexOf("Summary:", StringComparison.Ordinal);
        var summary = summaryAt < 0 ? string.Empty : ffmpegOutput[summaryAt..];
        return new LoudnessReading(
            number(integratedRegex().Match(summary)),
            number(peakRegex().Match(summary)));
    }

    private static double? number(Match match)
    {
        if (!match.Success)
        {
            return null;
        }

        // "-inf" (silence) fails to parse and so reads as unmeasurable.
        return double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value)
            ? value
            : null;
    }

    [GeneratedRegex(@"Integrated loudness:\s+I:\s+(\S+)\s+LUFS", RegexOptions.IgnoreCase)]
    private static partial Regex integratedRegex();

    [GeneratedRegex(@"True peak:\s+Peak:\s+(\S+)\s+dBFS", RegexOptions.IgnoreCase)]
    private static partial Regex peakRegex();
}
