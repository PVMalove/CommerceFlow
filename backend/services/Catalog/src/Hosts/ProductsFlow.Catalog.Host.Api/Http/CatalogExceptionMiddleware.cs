using ProductsFlow.Catalog.Application.Errors;
using ProductsFlow.Catalog.Domain.UnitOfWork;

namespace ProductsFlow.Catalog.Api.Http;

/// <summary>
/// Возвращает безопасные конверты ошибок для некорректных HTTP-запросов, нарушений бинарных потоков и неожиданных сбоев.
/// </summary>
/// <param name="next">Следующий обработчик конвейера.</param>
/// <param name="results">Фабрика HTTP-конвертов.</param>
/// <param name="logger">Журнал неожиданных сбоев без токенов и содержимого запроса.</param>
public sealed class CatalogExceptionMiddleware(
    RequestDelegate next,
    CatalogHttpResults results,
    ILogger<CatalogExceptionMiddleware> logger)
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
            var response = exception.StatusCode == 400
                ? results.InvalidRequest(context, exception)
                : results.TransportError(exception.StatusCode);
            await response.ExecuteAsync(context);
        }
        catch (CatalogTenantAccessDeniedException) when (!context.Response.HasStarted)
        {
            await results.TransportError(StatusCodes.Status403Forbidden).ExecuteAsync(context);
        }
        catch (CatalogShardNotAssignedException) when (!context.Response.HasStarted)
        {
            await results.Failure(
                    StatusCodes.Status400BadRequest,
                    "CATALOG_TENANT_SHARD_UNASSIGNED",
                    "Указанный tenant не назначен на активный шард витрины")
                .ExecuteAsync(context);
        }
        catch (CatalogCapacityExceededException exception) when (!context.Response.HasStarted)
        {
            context.Response.Headers.RetryAfter = exception.RetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            await results.Failure(
                    StatusCodes.Status503ServiceUnavailable,
                    "CATALOG_CAPACITY_EXCEEDED",
                    "Сервис каталога временно перегружен; повторите запрос позже")
                .ExecuteAsync(context);
        }
        catch (InvalidDataException exception) when (!context.Response.HasStarted)
        {
            CatalogApiLog.InvalidPayloadStream(
                logger,
                context.Request.Method,
                context.Request.Path.Value ?? string.Empty,
                exception.Message);
            await results.Validation([
                    new("file", "Файл не соответствует допустимому формату или превышает лимит размера")
                ])
                .ExecuteAsync(context);
        }
        catch (Exception exception) when (!context.Response.HasStarted)
        {
            CatalogApiLog.UnhandledHttpException(
                logger,
                context.Request.Method,
                context.Request.Path.Value ?? string.Empty,
                exception);
            await results.Failure(500, "INTERNAL_SERVER_ERROR", "Внутренняя ошибка сервера").ExecuteAsync(context);
        }
    }
}
