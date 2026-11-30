using System.Text;
using System.Text.RegularExpressions;

namespace HomeSpeaker.Server2.Services;

/// <summary>
/// Reads the ICY "now playing" title of an internet radio stream. This is a second connection to the
/// station next to the one cvlc plays from, so a stream costs roughly twice its bitrate (~128-320 kbit/s
/// extra); VLC doesn't expose the title on its stdout, so that is the price of showing it.
/// </summary>
public sealed partial class IcyMetadataReader : IDisposable
{
    // One pooled client for every reader: a new HttpClient per stream start leaked sockets and never saw
    // DNS changes. PooledConnectionLifetime makes long-lived pools pick up DNS changes.
    private static readonly HttpClient client = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        ConnectTimeout = TimeSpan.FromSeconds(15),
    })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    private readonly ILogger<IcyMetadataReader> logger;
    private readonly Lock gate = new();
    private CancellationTokenSource? cts;

    public event Action<string>? TitleChanged;

    public IcyMetadataReader(ILogger<IcyMetadataReader> logger)
    {
        this.logger = logger;
    }

    public void Start(string streamUrl)
    {
        CancellationToken token;
        lock (gate)
        {
            stopLocked();
            var source = new CancellationTokenSource();
            cts = source;

            // Capture the token now: Stop() may dispose the source before the task gets to run.
            token = source.Token;
        }

        _ = Task.Run(() => readAsync(streamUrl, token), CancellationToken.None);
    }

    public void Stop()
    {
        lock (gate)
        {
            stopLocked();
        }
    }

    private async Task readAsync(string streamUrl, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, streamUrl);
            request.Headers.Add("Icy-MetaData", "1");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);

            if (!response.Headers.TryGetValues("icy-metaint", out var values)
                || !int.TryParse(values.FirstOrDefault(), out var metaint)
                || metaint <= 0)
            {
                logger.LogDebug("Stream {Url} does not support ICY metadata", streamUrl);
                return;
            }

            logger.LogDebug("Reading ICY metadata from {Url} with metaint={Metaint}", streamUrl, metaint);

            using var stream = await response.Content.ReadAsStreamAsync(ct);
            var skipBuffer = new byte[4096];
            var lengthBuf = new byte[1];
            string? lastTitle = null;

            while (!ct.IsCancellationRequested)
            {
                // Skip metaint bytes of audio data
                var remaining = metaint;
                while (remaining > 0)
                {
                    var toRead = Math.Min(remaining, skipBuffer.Length);
                    var read = await stream.ReadAsync(skipBuffer.AsMemory(0, toRead), ct);
                    if (read == 0)
                    {
                        return;
                    }

                    remaining -= read;
                }

                // Read the 1-byte metadata length indicator (actual length = byte * 16)
                if (await stream.ReadAsync(lengthBuf.AsMemory(0, 1), ct) == 0)
                {
                    return;
                }

                var metaLength = lengthBuf[0] * 16;

                if (metaLength == 0)
                {
                    continue;
                }

                // Read the metadata block
                var metaBuffer = new byte[metaLength];
                var metaOffset = 0;
                while (metaOffset < metaLength)
                {
                    var read = await stream.ReadAsync(metaBuffer.AsMemory(metaOffset, metaLength - metaOffset), ct);
                    if (read == 0)
                    {
                        return;
                    }

                    metaOffset += read;
                }

                var metadata = Encoding.UTF8.GetString(metaBuffer).TrimEnd('\0');
                var match = StreamTitleRegex().Match(metadata);
                if (!match.Success)
                {
                    continue;
                }

                var title = match.Groups[1].Value.Trim();
                if (string.IsNullOrEmpty(title) || title == lastTitle)
                {
                    continue;
                }

                lastTitle = title;
                logger.LogInformation("ICY stream title changed: {Title}", title);
                TitleChanged?.Invoke(title);
            }
        }
        catch (OperationCanceledException) { /* expected on Stop() */ }
        catch (Exception ex)
        {
            // Usually the station dropped; the player reconnects the stream and restarts this reader.
            logger.LogInformation("ICY metadata reader stopped for {Url}: {Error}", streamUrl, ex.Message);
        }
    }

    [GeneratedRegex(@"StreamTitle='([^']*)'")]
    private static partial Regex StreamTitleRegex();

    public void Dispose() => Stop();

    // Callers hold gate.
    private void stopLocked()
    {
        cts?.Cancel();
        cts?.Dispose();
        cts = null;
    }
}
