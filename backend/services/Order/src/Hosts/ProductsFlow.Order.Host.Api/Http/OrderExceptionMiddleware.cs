namespace ProductsFlow.Order.Host.Api.Http;

/// <summary>
/// Возвращает безопасные конверты ошибок для некорректных HTTP-запросов и неожиданных сбоев конвейера Order API.
/// </summary>
/// <param name="next">Следующий обработчик конвейера.</param>
/// <param name="results">Фабрика HTTP-конвертов.</param>
/// <param name="logger">Журнал неожиданных сбоев без токенов и содержимого запроса.</param>
public sealed class OrderExceptionMiddleware(
    RequestDelegate next,
    OrderHttpResults results,
    ILogger<OrderExceptionMiddleware> logger)
{
    /// <summary>
    /// Выполняет конвейер и преобразует только ещё не начатые ответы об ошибках.
    /// </summary>
    /// <param name="context">Текущий HTTP-запрос.</param>
    /// <returns>Задача <see cref="Task"/>, которая завершается после ответа или отмены запроса.</returns>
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
            OrderApiLog.UnhandledHttpException(
                logger,
                context.Request.Method,
                context.Request.Path.Value ?? string.Empty,
                exception);
            await results.Failure(StatusCodes.Status500InternalServerError, "INTERNAL_SERVER_ERROR",
                    "Внутренняя ошибка сервера")
                .ExecuteAsync(context);
        }
    }
}
