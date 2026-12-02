using System.Text.Json;

namespace TheAuthFit.API.Middleware;

/// <summary>
/// Last-resort safety net: catches any exception that escapes a controller/service without
/// being handled there, logs it (which - via Logging/DatabaseLoggerProvider - lands it in the
/// app_error_logs table the admin "System logs" page reads), and returns a clean, generic JSON
/// error instead of letting the raw exception/stack trace reach the UI.
///
/// Registered first in the pipeline (see Program.cs) so it wraps everything after it, including
/// auth, CORS, and every controller action.
/// </summary>
public class GlobalExceptionMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<GlobalExceptionMiddleware> _logger;

    public GlobalExceptionMiddleware(RequestDelegate next, ILogger<GlobalExceptionMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unhandled exception on {Method} {Path}", context.Request.Method, context.Request.Path);

            if (context.Response.HasStarted)
            {
                // Response body already partially written - nothing safe to do but let it go.
                throw;
            }

            context.Response.Clear();
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            context.Response.ContentType = "application/json";

            var payload = JsonSerializer.Serialize(new
            {
                message = "Something went wrong on our end. Please try again in a moment."
            });
            await context.Response.WriteAsync(payload);
        }
    }
}
