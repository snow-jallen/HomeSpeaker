namespace HomeSpeaker.Server2.Security;

/// <summary>
/// Spots browser requests sent by another site's page. Most of the API is open to the household (the iOS app sends no
/// cookie), so a body-less POST or a form post from any web page the household visits would otherwise reach it.
/// Browsers label such requests: <c>Sec-Fetch-Site: cross-site</c>, and an <c>Origin</c> that names a different
/// host or port. Native apps, curl and server-to-server calls send neither header, so they are never refused.
/// </summary>
public static class CrossSiteRequests
{
    /// <summary>True for an unsafe method (POST, PUT, PATCH, DELETE) sent by another site's page.</summary>
    public static bool IsForbiddenWrite(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return !HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method) && !HttpMethods.IsOptions(request.Method)
            && !HttpMethods.IsTrace(request.Method) && IsCrossSite(request);
    }

    /// <summary>True when the request says it comes from another site, or carries an Origin for another host or port.</summary>
    public static bool IsCrossSite(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var site = request.Headers["Sec-Fetch-Site"].ToString();
        if (string.Equals(site, "cross-site", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var origin = request.Headers.Origin.ToString();
        return origin.Length > 0 && !IsSameOrigin(origin, request);
    }

    /// <summary>True when <paramref name="origin"/> has the request's host and port ("null" and malformed origins never match).</summary>
    public static bool IsSameOrigin(string origin, HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return false;
        }

        var host = request.Host;
        var requestPort = host.Port ?? (string.Equals(request.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ? 443 : 80);
        return string.Equals(uri.IdnHost.Trim('[', ']'), host.Host.Trim('[', ']'), StringComparison.OrdinalIgnoreCase) && uri.Port == requestPort;
    }
}
