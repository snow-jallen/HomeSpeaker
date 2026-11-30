namespace HomeSpeaker.Server2.Endpoints;

/// <summary>Log category for the REST endpoints (<c>ILogger&lt;HomeSpeakerApi&gt;</c>), and the names they share.</summary>
public sealed class HomeSpeakerApi
{
    /// <summary>The authorization policy that admin-only routes require. It passes when no admin PIN is set.</summary>
    public const string AdminPolicy = "Admin";

    private HomeSpeakerApi()
    {
    }
}
