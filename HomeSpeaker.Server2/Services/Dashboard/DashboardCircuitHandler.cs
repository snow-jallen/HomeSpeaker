using Microsoft.AspNetCore.Components.Server.Circuits;

namespace HomeSpeaker.Server2.Services.Dashboard;

/// <summary>
/// Pauses the circuit's <see cref="DashboardState"/> while its browser is disconnected (a phone put away, a tab in
/// the background, the kiosk's Wi-Fi dropping) and resumes it on reconnect, so a circuit waiting to be reconnected
/// or retired runs no timers and renders nothing.
/// </summary>
public sealed class DashboardCircuitHandler : CircuitHandler
{
    private readonly DashboardState dashboard;
    private readonly ILogger<DashboardCircuitHandler> logger;

    public DashboardCircuitHandler(DashboardState dashboard, ILogger<DashboardCircuitHandler> logger)
    {
        this.dashboard = dashboard;
        this.logger = logger;
    }

    public override Task OnConnectionDownAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        dashboard.Pause();
        return Task.CompletedTask;
    }

    public override Task OnConnectionUpAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        // Don't hold up the reconnect handshake for the catch-up refresh.
        _ = resumeAsync();
        return Task.CompletedTask;
    }

    private async Task resumeAsync()
    {
        try
        {
            await dashboard.ResumeAsync();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Resuming the dashboard after a reconnect failed");
        }
    }
}
