namespace HomeSpeaker.Server2.Endpoints;

/// <summary>
/// How API requests report failures: an exception thrown by an endpoint under <c>/api</c> is logged (by the
/// exception handler middleware) and answered with a generic RFC 7807 problem, never the exception's message or
/// the HTML error page. Endpoints therefore don't wrap their bodies in try/catch just to format an error.
/// Needs <c>AddProblemDetails()</c>.
/// </summary>
public static class ApiErrorHandling
{
    public static IApplicationBuilder UseApiExceptionHandler(this IApplicationBuilder app) =>
        app.UseWhen(
            context => context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase),
            api => api.UseExceptionHandler(new ExceptionHandlerOptions
            {
                // A malformed body or missing parameter is the caller's mistake (minimal APIs throw these in Development).
                StatusCodeSelector = ex => ex is BadHttpRequestException bad ? bad.StatusCode : StatusCodes.Status500InternalServerError,
            }));
}
