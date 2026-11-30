using HomeSpeaker.Shared;

namespace HomeSpeaker.Server2.Services;

/// <summary>
/// Station-art search and upload for the Streams page. Calls the services directly (it used to call this app's own
/// REST API over HTTP, which depended on the server being able to reach itself by the browser's host name).
/// </summary>
public class ImagePickerService
{
    private readonly ImageSearchService imageSearch;
    private readonly RadioStreamService radioStreams;
    private readonly ILogger<ImagePickerService> logger;

    public ImagePickerService(ImageSearchService imageSearch, RadioStreamService radioStreams, ILogger<ImagePickerService> logger)
    {
        this.imageSearch = imageSearch;
        this.radioStreams = radioStreams;
        this.logger = logger;
    }

    public async Task<List<ImageSearchResult>> SearchImagesAsync(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        try
        {
            return await imageSearch.SearchAsync(query);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Image search failed for query: {Query}", query);
            return [];
        }
    }

    /// <summary>Saves the image as station art and returns its file name, or null when it isn't an allowed image.</summary>
    public async Task<string?> UploadImageAsync(byte[] fileBytes, string fileName, string contentType)
    {
        ArgumentNullException.ThrowIfNull(fileBytes);
        try
        {
            using var stream = new MemoryStream(fileBytes, writable: false);
            var file = new FormFile(stream, 0, fileBytes.Length, "file", fileName)
            {
                Headers = new HeaderDictionary(),
                ContentType = contentType,
            };
            return await radioStreams.UploadFaviconAsync(file);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Upload failed");
            return null;
        }
    }
}
