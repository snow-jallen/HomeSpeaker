using HomeSpeaker.Server2.Services;
using HomeSpeaker.Server2.Services.AlbumArt;
using Microsoft.AspNetCore.Mvc;

namespace HomeSpeaker.Server2.Endpoints;

/// <summary>
/// <c>/api/streams/...</c>: finding and uploading radio station art. The Streams page calls these through
/// <see cref="ImagePickerService"/>, a server-side HttpClient that carries no admin cookie, so they stay open; an
/// upload must really be an image (checked by its bytes) and is saved under a generated name.
/// </summary>
public static class StreamImageEndpoints
{
    private const int SignatureBytes = 16;

    public static IEndpointRouteBuilder MapStreamImageApi(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/streams").WithTags("Radio");

        // GET /api/streams/image-search?q={query}
        group.MapGet("/image-search", searchImages)
            .WithName("SearchStreamImages")
            .WithSummary("Search the web for station art");

        // POST /api/streams/upload-image (multipart form, field "file")
        group.MapPost("/upload-image", uploadImage)
            .WithName("UploadStreamImage")
            .WithSummary("Upload station art (PNG, JPEG, GIF, ICO or WebP, under 2 MB)")
            .DisableAntiforgery();

        return app;
    }

    private static async Task<IResult> searchImages([FromQuery] string? q, [FromServices] ImageSearchService imageSearch)
    {
        if (string.IsNullOrWhiteSpace(q))
        {
            return Results.BadRequest(new { Error = "Query is required" });
        }

        var results = await imageSearch.SearchAsync(q);
        return Results.Ok(results);
    }

    private static async Task<IResult> uploadImage(IFormFile file, [FromServices] RadioStreamService radioStreamService, CancellationToken cancellationToken)
    {
        if (!RadioStreamService.AllowedImageTypes.Contains(file.ContentType))
        {
            return Results.BadRequest(new { Error = "File must be an image (PNG, JPG, GIF, ICO, WebP)" });
        }

        if (file.Length > RadioStreamService.MaxFaviconBytes)
        {
            return Results.BadRequest(new { Error = "File must be under 2MB" });
        }

        // The declared type is the browser's guess; make sure the bytes are an image too.
        var head = new byte[SignatureBytes];
        int read;
        await using (var stream = file.OpenReadStream())
        {
            read = await stream.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, cancellationToken);
        }

        var signature = head.AsSpan(0, read);
        if (ImageSignature.DetectMimeType(signature) is null && !ImageSignature.IsIcon(signature))
        {
            return Results.BadRequest(new { Error = "File must be an image (PNG, JPG, GIF, ICO, WebP)" });
        }

        var filename = await radioStreamService.UploadFaviconAsync(file);
        if (filename == null)
        {
            return Results.Problem("Failed to save image");
        }

        return Results.Ok(new { Filename = filename });
    }
}
