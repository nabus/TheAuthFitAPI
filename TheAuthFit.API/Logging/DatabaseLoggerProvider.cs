using Microsoft.AspNetCore.Http;
using TheAuthFit.API.Data;
using TheAuthFit.API.Models;

namespace TheAuthFit.API.Logging;

/// <summary>
/// Taps into the ILogger&lt;T&gt; that every controller/service already takes in its constructor
/// and persists any Warning/Error/Critical entry into the app_error_logs table, so the "System
/// logs" admin page can show it. Nothing else needs to change - an existing call such as
/// _logger.LogError(ex, "...") starts showing up here automatically.
///
/// Registered as a singleton ILoggerProvider (see Program.cs), so it can't take a scoped
/// DbContext directly - it resolves one per log write via IServiceScopeFactory instead. Writes
/// are fire-and-forget (Task.Run) and swallow every exception internally: logging must never be
/// able to crash the request it's trying to describe, or recurse into itself.
/// </summary>
public class DatabaseLoggerProvider : ILoggerProvider
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IHttpContextAccessor _httpContextAccessor;

    public DatabaseLoggerProvider(IServiceScopeFactory scopeFactory, IHttpContextAccessor httpContextAccessor)
    {
        _scopeFactory = scopeFactory;
        _httpContextAccessor = httpContextAccessor;
    }

    public ILogger CreateLogger(string categoryName) =>
        new DatabaseLogger(categoryName, _scopeFactory, _httpContextAccessor);

    public void Dispose() { }

    private class DatabaseLogger : ILogger
    {
        private readonly string _categoryName;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly IHttpContextAccessor _httpContextAccessor;

        public DatabaseLogger(string categoryName, IServiceScopeFactory scopeFactory, IHttpContextAccessor httpContextAccessor)
        {
            _categoryName = categoryName;
            _scopeFactory = scopeFactory;
            _httpContextAccessor = httpContextAccessor;
        }

        // Only our own application code, and only warnings and above - keeps framework/EF-Core
        // internal noise out of the table and avoids any chance of a feedback loop.
        public bool IsEnabled(LogLevel logLevel) =>
            logLevel >= LogLevel.Warning && _categoryName.StartsWith("TheAuthFit.", StringComparison.Ordinal);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;

            string message;
            try { message = formatter(state, exception); }
            catch { return; }

            string? requestPath = null;
            string? requestMethod = null;
            try
            {
                var httpContext = _httpContextAccessor.HttpContext;
                if (httpContext is not null)
                {
                    requestPath = httpContext.Request.Path.Value;
                    requestMethod = httpContext.Request.Method;
                }
            }
            catch { /* ignore - logging must never throw */ }

            var entry = new AppErrorLog
            {
                OccurredAt = DateTime.UtcNow,
                Level = logLevel.ToString(),
                Category = _categoryName,
                Message = message,
                ExceptionType = exception?.GetType().FullName,
                StackTrace = exception?.ToString(),
                RequestPath = requestPath,
                RequestMethod = requestMethod,
            };

            var scopeFactory = _scopeFactory;
            _ = Task.Run(async () =>
            {
                try
                {
                    using var scope = scopeFactory.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                    db.AppErrorLogs.Add(entry);
                    await db.SaveChangesAsync();
                }
                catch
                {
                    // Never let a logging failure surface anywhere - there's nowhere safe to report it.
                }
            });
        }
    }
}
