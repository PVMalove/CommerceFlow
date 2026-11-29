using ProductsFlow.Storefront.Application.Errors;

namespace ProductsFlow.Storefront.Host.Api.Http;

/// <summary>
/// Глобальный предохранитель необработанных исключений BFF: преобразует сбои в безопасный
/// публичный JSON-конверт <c>{"error": {...}}</c> без утечки трассировок и имён внутренних сервисов.
/// </summary>
public sealed class BffExceptionMiddleware(
    RequestDelegate next,
    ILogger<BffExceptionMiddleware> logger)
{
    /// <summary>Перехватывает необработанные исключения в HTTP-конвейере BFF.</summary>
    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        try
        {
            await next(context);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // Клиент разорвал соединение — ничего не дописываем.
        }
        catch (OperationCanceledException)
        {
            await WriteErrorIfPossibleAsync(context, BffErrors.UpstreamTimeout());
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Unhandled exception in ProductsFlow BFF for request {RequestId}.", context.TraceIdentifier);
            await WriteErrorIfPossibleAsync(context, BffErrors.BadGateway());
        }
    }

    private static async Task WriteErrorIfPossibleAsync(HttpContext context, BffError error)
    {
        if (context.Response.HasStarted)
        {
            return;
        }

        context.Response.Clear();
        context.Response.StatusCode = error.HttpStatusCode;
        context.Response.Headers.CacheControl = "no-store";
        await context.Response.WriteAsJsonAsync(error.ToResponse(), context.RequestAborted);
    }
}
