namespace HomeSpeaker.Server2.Services.AlbumArt;

/// <summary>
/// Tells an image's type from its leading bytes, never from what a client or a tag claims, so bytes that are really
/// HTML or SVG can't be served as an image that runs script in the app's origin.
/// </summary>
public static class ImageSignature
{
    private static readonly byte[] iconMagic = [0x00, 0x00, 0x01, 0x00];

    /// <summary>"image/jpeg", "image/png", "image/gif" or "image/webp", or null for anything else.</summary>
    public static string? DetectMimeType(ReadOnlySpan<byte> bytes)
    {
        if (AlbumArtImage.DetectMimeType(bytes) is { } jpegOrPng)
        {
            return jpegOrPng;
        }

        if (bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8))
        {
            return "image/gif";
        }

        if (bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes.Slice(8, 4).SequenceEqual("WEBP"u8))
        {
            return "image/webp";
        }

        return null;
    }

    /// <summary>True for a Windows icon (.ico), which station art may also be.</summary>
    public static bool IsIcon(ReadOnlySpan<byte> bytes) => bytes.StartsWith(iconMagic);
}
