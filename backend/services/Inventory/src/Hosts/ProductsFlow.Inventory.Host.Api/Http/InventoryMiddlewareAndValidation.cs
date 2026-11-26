namespace ProductsFlow.Inventory.Host.Api.Http;

/// <summary>
/// Middleware безопасной обработки ошибок HTTP-конвейера Inventory API (<c>422</c> на битые запросы, <c>500</c> без утечек).
/// </summary>
/// <param name="next">Следующий шаг конвейера.</param>
/// <param name="results">Фабрика HTTP-конвертов.</param>
/// <param name="logger">Структурированный журнал ошибок.</param>
public sealed class InventoryExceptionMiddleware(
    RequestDelegate next,
    InventoryHttpResults results,
    ILogger<InventoryExceptionMiddleware> logger)
{
    /// <summary>
    /// Выполняет следующий делегат и перехватывает ошибки привязки и необработанные исключения.
    /// </summary>
    /// <param name="context">Текущий HTTP-контекст.</param>
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
            if (context.Response.StatusCode >= 400 && !context.Response.HasStarted)
            {
                await results.TransportError(context.Response.StatusCode).ExecuteAsync(context);
            }
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            context.Abort();
        }
        catch (BadHttpRequestException exception) when (!context.Response.HasStarted)
        {
            var response = exception.StatusCode == StatusCodes.Status400BadRequest
                ? results.InvalidRequest(context, exception)
                : results.TransportError(exception.StatusCode);
            await response.ExecuteAsync(context);
        }
        catch (Exception exception) when (!context.Response.HasStarted)
        {
            InventoryApiLog.UnhandledHttpException(
                logger,
                context.Request.Method,
                context.Request.Path.Value ?? string.Empty,
                exception);
            await results.Failure(
                    StatusCodes.Status500InternalServerError,
                    "INTERNAL_SERVER_ERROR",
                    "Внутренняя ошибка сервера")
                .ExecuteAsync(context);
        }
    }
}
