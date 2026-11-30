namespace HomeSpeaker.Server2.Security;

/// <summary>
/// The checks every request passes before anything else runs: the client is on the household's network, the Host is a
/// name the household uses, and an unsafe request (or the Blazor circuit) doesn't come from another site's page.
/// </summary>
public sealed class RequestGuards
{
    public const string AllowPublicClientsKey = "Security:AllowPublicClients";

    private readonly HostAllowList hosts;
    private readonly bool allowPublicClients;

    public RequestGuards(HostAllowList hosts, bool allowPublicClients)
    {
        this.hosts = hosts;
        this.allowPublicClients = allowPublicClients;
    }

    public static RequestGuards FromConfiguration(IConfiguration configuration, string hostHostnamePath)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return new RequestGuards(
            HostAllowList.FromConfiguration(configuration, hostHostnamePath),
            string.Equals(configuration[AllowPublicClientsKey]?.Trim(), "true", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The status code to refuse the request with, or null to let it through.</summary>
    public int? Check(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        // A household that forwards a port to a speaker would otherwise open it to the internet. There is deliberately no
        // ForwardedHeaders middleware, so this is the real peer address. No address (in-process test host) is not a
        // network client.
        var remote = context.Connection.RemoteIpAddress;
        if (!allowPublicClients && remote is not null && !NetworkAddresses.IsLocalNetwork(remote))
        {
            return StatusCodes.Status403Forbidden;
        }

        if (!hosts.IsAllowed(context.Request.Host.Host))
        {
            return StatusCodes.Status400BadRequest;
        }

        if (CrossSiteRequests.IsForbiddenWrite(context.Request))
        {
            return StatusCodes.Status403Forbidden;
        }

        // The Blazor circuit (negotiate POST and the WebSocket GET) runs as whoever opened it, admin pages included.
        if (context.Request.Path.StartsWithSegments("/_blazor", StringComparison.OrdinalIgnoreCase) && CrossSiteRequests.IsCrossSite(context.Request))
        {
            return StatusCodes.Status403Forbidden;
        }

        return null;
    }
}
