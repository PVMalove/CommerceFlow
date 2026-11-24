using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using ProductsFlow.Observability.Abstractions;

namespace ProductsFlow.Observability.Middleware;

// Authentication is performed by the endpoint; the verified subject here is for logs only.
/// <summary>
/// Контекст корреляции запроса (<c>X-Request-ID</c>, W3C <c>trace_id</c>/<c>span_id</c>) и zero-alloc логирование длительности
/// через <c>[LoggerMessage]</c>. Не доверяет внешним заголовкам <c>X-User-Id</c>/<c>X-User-Role</c> и не заменяет авторизацию.
/// </summary>
/// <param name="next">Следующий обработчик HTTP-конвейера.</param>
/// <param name="logger">Журнал процесса; секреты и содержимое токенов в него не передаются.</param>
/// <param name="verifier">Проверка субъекта токена; <c>null</c> отключает обогащение журнала субъектом.</param>
public sealed class RequestContextMiddleware(
    RequestDelegate next,
    ILogger<RequestContextMiddleware> logger,
    ITokenVerifier? verifier = null)
{
    private const int MaxRequestIdLength = 128;

    /// <summary>
    /// Добавляет контекст запроса в журнал и заголовок ответа; проверенный субъект используется только для журналирования.
    /// </summary>
    /// <param name="context">HTTP-запрос и ответ для следующего обработчика.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    public async Task InvokeAsync(HttpContext context)
    {
        var requestId = ResolveRequestId(context.Request.Headers["X-Request-ID"].ToString());
        var activity = Activity.Current;
        var traceId = activity?.TraceId.ToString();
        var spanId = activity?.SpanId.ToString();

        activity?.SetTag("http.request_id", requestId);

        string? actor = null;
        if (verifier is not null && context.Request.Headers.TryGetValue("Authorization", out var authValues))
        {
            var auth = authValues.ToString();
            if (auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    actor = await verifier.VerifySubjectAsync(auth[7..], context.RequestAborted);
                }
                catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    RequestContextLog.TokenVerificationFailed(logger, requestId, exception.GetType().Name);
                }
            }
        }

        // Один компактный scope-массив вместо двух Dictionary на каждый запрос.
        using var scope = logger.BeginScope(new KeyValuePair<string, object?>[]
        {
            new("request_id", requestId),
            new("trace_id", traceId),
            new("span_id", spanId),
            new("actor_id", actor)
        });

        var started = Stopwatch.GetTimestamp();
        var statusCode = StatusCodes.Status500InternalServerError;
        context.Response.OnStarting(static state =>
        {
            var (response, id) = ((HttpResponse, string))state;
            response.Headers["X-Request-ID"] = id;
            return Task.CompletedTask;
        }, (context.Response, requestId));

        try
        {
            await next(context);
            statusCode = context.Response.StatusCode;
        }
        finally
        {
            if (!Inject.IsInfrastructureNoisePath(context.Request.Path))
            {
                RequestContextLog.RequestCompleted(
                    logger,
                    context.Request.Method,
                    context.Request.Path.Value ?? string.Empty,
                    statusCode,
                    Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                    requestId,
                    traceId,
                    actor);
            }
        }
    }

    private static string ResolveRequestId(string rawHeader)
    {
        if (string.IsNullOrWhiteSpace(rawHeader) || rawHeader.Length > MaxRequestIdLength)
        {
            return Guid.NewGuid().ToString("D");
        }

        // Защита от log injection (CR/LF и управляющие символы).
        foreach (var ch in rawHeader.AsSpan())
        {
            if (char.IsControl(ch))
            {
                return Guid.NewGuid().ToString("D");
            }
        }

        return rawHeader;
    }
}
