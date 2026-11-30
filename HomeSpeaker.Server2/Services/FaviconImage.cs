namespace HomeSpeaker.Server2.Services;

/// <summary>
/// Recognises station art by its first bytes (JPEG, PNG, GIF, WebP, ICO), never by the Content-Type or file name the
/// sender chose. Everything else, SVG included (it can carry script), is refused, and the saved file's extension comes
/// from what the bytes are, so /favicons only ever serves real raster images.
/// </summary>
public static class FaviconImage
{
    private static readonly byte[] jpeg = [0xFF, 0xD8, 0xFF];
    private static readonly byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] gif87 = "GIF87a"u8.ToArray();
    private static readonly byte[] gif89 = "GIF89a"u8.ToArray();
    private static readonly byte[] riff = "RIFF"u8.ToArray();
    private static readonly byte[] webp = "WEBP"u8.ToArray();
    private static readonly byte[] ico = [0x00, 0x00, 0x01, 0x00];

    /// <summary>The file extension for the image these bytes are (".jpg", ".png", ".gif", ".webp", ".ico"), or null.</summary>
    public static string? DetectExtension(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith(jpeg))
        {
            return ".jpg";
        }

        if (bytes.StartsWith(png))
        {
            return ".png";
        }

        if (bytes.StartsWith(gif87) || bytes.StartsWith(gif89))
        {
            return ".gif";
        }

        if (bytes.Length >= 12 && bytes.StartsWith(riff) && bytes[8..12].SequenceEqual(webp))
        {
            return ".webp";
        }

        // ICONDIR: reserved 0, type 1 (icon), then at least one image.
        if (bytes.Length >= 6 && bytes.StartsWith(ico) && (bytes[4] | (bytes[5] << 8)) > 0)
        {
            return ".ico";
        }

        return null;
    }

    /// <summary>Reads at most <paramref name="maxBytes"/> from <paramref name="stream"/>; null when there is more.</summary>
    public static async Task<byte[]?> ReadAtMostAsync(Stream stream, long maxBytes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > maxBytes)
            {
                return null;
            }

            await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }

        return buffer.ToArray();
    }
}
