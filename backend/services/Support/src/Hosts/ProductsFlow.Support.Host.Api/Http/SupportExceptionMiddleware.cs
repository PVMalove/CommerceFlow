using Microsoft.AspNetCore.Mvc;

namespace ProductsFlow.Support.Host.Api.Http;

/// <summary>
/// Middleware глобальной обработки неперехваченных исключений Support API в формате RFC 9457 <see cref="ProblemDetails"/>
/// с сохранением корреляционного <c>traceId</c> и безопасной обработкой отмены запроса (<c>499</c>).
/// </summary>
/// <param name="next">Следующий делегат конвейера ASP.NET Core.</param>
/// <param name="logger">Структурированный журнал исключений.</param>
public sealed class SupportExceptionMiddleware(
    RequestDelegate next,
    ILogger<SupportExceptionMiddleware> logger)
{
    /// <summary>
    /// Выполняет следующий шаг конвейера и преобразует непредвиденные ошибки в <see cref="ProblemDetails"/>.
    /// </summary>
    /// <param name="context">Текущий HTTP-контекст.</param>
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            if (!context.Response.HasStarted)
            {
                context.Response.StatusCode = 499;
            }
        }
        catch (BadHttpRequestException badRequest)
        {
            if (context.Response.HasStarted)
            {
                throw;
            }

            var status = badRequest.StatusCode is >= 400 and < 500
                ? badRequest.StatusCode
                : StatusCodes.Status400BadRequest;

            await WriteProblemAsync(context, status, "invalid_request", "Некорректный HTTP-запрос.");
        }
        catch (Exception exception)
        {
            SupportApiLog.UnhandledException(logger, exception, context.Request.Method, context.Request.Path);
            if (context.Response.HasStarted)
            {
                throw;
            }

            await WriteProblemAsync(
                context,
                StatusCodes.Status503ServiceUnavailable,
                "service_unavailable",
                "Сервис поддержки временно недоступен.");
        }
    }

    private static Task WriteProblemAsync(HttpContext context, int statusCode, string code, string detail)
    {
        var problem = new ProblemDetails
        {
            Status = statusCode,
            Title = code,
            Detail = detail,
            Instance = context.Request.Path
        };
        problem.Extensions["code"] = code;
        problem.Extensions["traceId"] = context.TraceIdentifier;

        context.Response.StatusCode = statusCode;
        return context.Response.WriteAsJsonAsync(problem, options: null, contentType: "application/problem+json");
    }
}

/// <summary>
/// Структурированные журналы веб-хоста Support API через <c>[LoggerMessage]</c>.
/// </summary>
internal static partial class SupportApiLog
{
    [LoggerMessage(
        EventId = 7201,
        Level = LogLevel.Error,
        Message = "Unhandled exception while processing Support API {Method} {Path}")]
    internal static partial void UnhandledException(ILogger logger, Exception exception, string method, string path);
}
