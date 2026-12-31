using Microsoft.AspNetCore.Diagnostics;

namespace Shopper.Apps.Aster.Setup;

/// <summary>
/// Writes down every failure before the error page answers it. ASP.NET Core stops logging an exception once a handler
/// takes it, so without this a shop's box would fail and leave nothing to find out why.
/// </summary>
internal sealed partial class FailureLog(ILogger<FailureLog> log) : IExceptionHandler
{
    public ValueTask<bool> TryHandleAsync(HttpContext http, Exception exception, CancellationToken ct)
    {
        Failed(
            log,
            exception,
            http.Request.Method,
            http.Features.Get<IExceptionHandlerFeature>()?.Endpoint is RouteEndpoint route ? route.RoutePattern.RawText : null
        );
        return ValueTask.FromResult(false);
    }

    [LoggerMessage(LogLevel.Error, "{Method} {Path} failed")]
    private static partial void Failed(ILogger log, Exception exception, string method, string? path);
}
