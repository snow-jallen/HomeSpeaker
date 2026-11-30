using HomeSpeaker.Server2.Services.LiveActivities;
using HomeSpeaker.Shared;
using Microsoft.AspNetCore.Mvc;

namespace HomeSpeaker.Server2.Endpoints;

/// <summary><c>/api/homespeaker/live-activities/{activityId}</c>: iOS Live Activity push-token registration.</summary>
public static class LiveActivityEndpoints
{
    internal static void Map(RouteGroupBuilder group)
    {
        // PUT /api/homespeaker/live-activities/{activityId}
        group.MapPut("/live-activities/{activityId}", registerLiveActivity)
            .WithName("RegisterLiveActivity")
            .WithSummary("Register a Live Activity push token")
            .WithDescription("Registers (or replaces) the ActivityKit push token for a Live Activity so the server keeps it updated with the player status for up to 12 hours");

        // DELETE /api/homespeaker/live-activities/{activityId}
        group.MapDelete("/live-activities/{activityId}", unregisterLiveActivity)
            .WithName("UnregisterLiveActivity")
            .WithSummary("Unregister a Live Activity")
            .WithDescription("Stops updating the Live Activity; succeeds even if it wasn't registered");
    }

    private static IResult registerLiveActivity(
        [FromRoute] string activityId,
        [FromBody] LiveActivityRegistrationRequest request,
        [FromServices] LiveActivityRegistry registry,
        [FromServices] ILogger<HomeSpeakerApi> logger)
    {
        try
        {
            var registration = registry.Register(activityId, request.PushToken);
            logger.LogInformation("Registered Live Activity {ActivityId} (expires {ExpiresAt:u})", registration.ActivityId, registration.ExpiresAt);
            return Results.NoContent();
        }
        catch (ArgumentException ex)
        {
            // The registry's own validation messages (id or token missing, malformed or too long).
            return Results.ValidationProblem(new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["request"] = [ex.Message],
            });
        }
    }

    private static IResult unregisterLiveActivity(
        [FromRoute] string activityId,
        [FromServices] LiveActivityRegistry registry,
        [FromServices] ILogger<HomeSpeakerApi> logger)
    {
        if (registry.Remove(activityId))
        {
            logger.LogInformation("Unregistered Live Activity {ActivityId}", activityId);
        }

        return Results.NoContent();
    }
}
