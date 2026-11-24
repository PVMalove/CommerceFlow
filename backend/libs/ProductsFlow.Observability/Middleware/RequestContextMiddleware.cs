using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using ProductsFlow.Observability.Abstractions;

namespace ProductsFlow.Observability.Middleware;

// Authentication is performed by the endpoint; the verified subject here is for logs only.
/// <summary>
/// Контекст запроса и журналирование длительности; не заменяет авторизацию endpoint.
/// </summary>
/// <param name="next">Следующий обработчик HTTP-конвейера.</param>
/// <param name="logger">Журнал процесса; секреты и содержимое токенов в него не передаются.</param>
/// <param name="verifier">Проверка субъекта токена; <c>null</c> отключает обогащение журнала субъектом.</param>
public sealed class RequestContextMiddleware(
    RequestDelegate next,
    ILogger<RequestContextMiddleware> logger,
    ITokenVerifier? verifier = null)
{
    /// <summary>
    /// Добавляет контекст запроса в журнал и заголовок ответа; проверенный субъект используется только для журналирования.
    /// </summary>
    /// <param name="context">HTTP-запрос и ответ для следующего обработчика.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после выполнения операции.</returns>
    public async Task InvokeAsync(HttpContext context)
    {
        var requestId = context.Request.Headers["X-Request-ID"].FirstOrDefault();
        if (string.IsNullOrEmpty(requestId))
        {
            requestId = Guid.NewGuid().ToString();
        }

        var trace = Activity.Current;
        using var scope = logger.BeginScope(new Dictionary<string, object?>
        {
            ["request_id"] = requestId, ["trace_id"] = trace?.TraceId.ToString(), ["span_id"] = trace?.SpanId.ToString()
        });
        string? actor = null;
        var auth = context.Request.Headers.Authorization.ToString();
        if (verifier is not null && auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                actor = await verifier.VerifySubjectAsync(auth[7..], context.RequestAborted);
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                logger.LogWarning("Не удалось верифицировать bearer-токен");
            }
        }

        using var actorScope = logger.BeginScope(new Dictionary<string, object?> { ["actor_id"] = actor });
        var started = Stopwatch.GetTimestamp();
        var statusCode = 500;
        context.Response.OnStarting(() =>
        {
            context.Response.Headers["X-Request-ID"] = requestId;
            return Task.CompletedTask;
        });
        try
        {
            await next(context);
            statusCode = context.Response.StatusCode;
        }
        finally
        {
            if (context.Request.Path != "/metrics")
            {
                logger.LogInformation(
                    "{method} {path} request_id={request_id} x_user_id={x_user_id} x_user_role={x_user_role} status_code={status_code} duration_ms={duration_ms}",
                    context.Request.Method, context.Request.Path.Value, requestId,
                    context.Request.Headers["X-User-Id"].ToString(), context.Request.Headers["X-User-Role"].ToString(),
                    statusCode, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }
        }
    }
}
