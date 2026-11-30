using HomeSpeaker.Server2.Settings;

namespace HomeSpeaker.Server2.Endpoints;

/// <summary>
/// The settings page's data as a REST API, for automation and tests (the page itself saves in-process). All
/// routes need the "Admin" policy; cross-site browser writes are refused for every route by the request guards
/// (<see cref="Security.RequestGuards"/>).
/// </summary>
public static class SettingsEndpoints
{
    /// <summary>Response header on a PUT that cleared a saved secret (see <see cref="SavedSecretPolicy"/>), one per secret.</summary>
    public const string NoticeHeader = "X-HomeSpeaker-Settings-Notice";

    public static IEndpointRouteBuilder MapSettingsApi(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/settings").RequireAuthorization("Admin");

        group.MapGet("", (IConfiguration configuration, IServiceProvider services) =>
            Results.Ok(SettingsForm.Read(configuration, loadDatabase(services))));

        group.MapPut("", (Dictionary<string, string?> submitted, HttpContext context, IConfiguration configuration, IServiceProvider services, ISettingsWriter writer) =>
        {
            var errors = SettingsForm.Validate(submitted);
            if (errors.Count > 0)
            {
                return Results.ValidationProblem(errors.ToDictionary(e => e.Key, e => new[] { e.Value }, StringComparer.OrdinalIgnoreCase));
            }

            var database = loadDatabase(services);
            var secrets = SavedSecretPolicy.Apply(configuration, database, SettingsForm.Changes(SettingsForm.Read(configuration, database), submitted));
            if (secrets.Errors.Count > 0)
            {
                return Results.ValidationProblem(secrets.Errors.ToDictionary(e => e.Key, e => new[] { e.Value }, StringComparer.OrdinalIgnoreCase));
            }

            var changes = secrets.Changes;
            foreach (var note in secrets.Notes)
            {
                // The body stays the field list; say which secrets were cleared in a header.
                context.Response.Headers.Append(NoticeHeader, note);
            }

            if (changes.Count > 0)
            {
                try
                {
                    writer.Save(changes);
                }
                catch (InvalidOperationException ex)
                {
                    return Results.Problem(ex.Message, statusCode: StatusCodes.Status409Conflict);
                }
            }

            return Results.Ok(SettingsForm.Read(configuration, loadDatabase(services)));
        });

        group.MapPost("/restart", (HttpContext context, IAppRestarter restarter) =>
        {
            // Stop only once the 202 has gone out, so the caller sees it.
            context.Response.OnCompleted(() =>
            {
                restarter.Restart();
                return Task.CompletedTask;
            });
            return Results.Accepted();
        });

        return app;
    }

    private static IReadOnlyDictionary<string, string> loadDatabase(IServiceProvider services) =>
        services.GetService<SqliteSettingsStore>()?.LoadAll() ?? new Dictionary<string, string>();
}
