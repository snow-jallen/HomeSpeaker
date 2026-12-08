namespace HomeSpeaker.Server2.Services.ChurchMusic;

/// <summary>The Church's music site, and the check that keeps downloads on it.</summary>
public static class ChurchMusicUrls
{
    public static readonly Uri Site = new("https://www.churchofjesuschrist.org/");

    /// <summary>The library's landing page; its HTML carries the whole catalog.</summary>
    public const string LibraryPath = "media/music?lang=eng";

    /// <summary>The collection's page on the Church's site, for a "view on the site" link.</summary>
    public static Uri CollectionPage(string slug) => new(Site, $"media/music/collections/{Uri.EscapeDataString(slug)}?lang=eng");

    /// <summary>
    /// True for an https URL on churchofjesuschrist.org or one of its subdomains (audio is on assets.churchofjesuschrist.org,
    /// covers on www). The URLs come from the site's JSON, so this keeps a changed or tampered answer from making the
    /// speaker fetch anything else.
    /// </summary>
    public static bool IsChurchUrl(Uri? url) =>
        url is { IsAbsoluteUri: true } &&
        url.Scheme == Uri.UriSchemeHttps &&
        url.IsDefaultPort &&
        (url.Host.Equals("churchofjesuschrist.org", StringComparison.OrdinalIgnoreCase) ||
         url.Host.EndsWith(".churchofjesuschrist.org", StringComparison.OrdinalIgnoreCase));

    public static Uri? TryParse(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var url) && IsChurchUrl(url) ? url : null;
}
