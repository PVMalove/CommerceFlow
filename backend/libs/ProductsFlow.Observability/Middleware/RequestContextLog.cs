using Microsoft.Extensions.Logging;

namespace ProductsFlow.Observability.Middleware;

/// <summary>
/// Source-generated структурированное логирование HTTP-запросов (0 боксинга <c>int</c>/<c>double</c> на горячем пути).
/// </summary>
internal static partial class RequestContextLog
{
    [LoggerMessage(
        EventId = 1001,
        Level = LogLevel.Information,
        Message =
            "HTTP {Method} {Path} responded {StatusCode} in {DurationMs:F2} ms (request_id={RequestId}, trace_id={TraceId}, actor_id={ActorId})")]
    internal static partial void RequestCompleted(
        ILogger logger,
        string method,
        string path,
        int statusCode,
        double durationMs,
        string requestId,
        string? traceId,
        string? actorId);

    [LoggerMessage(
        EventId = 1002,
        Level = LogLevel.Warning,
        Message = "Bearer token log-only verification failed (request_id={RequestId}, error_type={ErrorType})")]
    internal static partial void TokenVerificationFailed(
        ILogger logger,
        string requestId,
        string errorType);
}
