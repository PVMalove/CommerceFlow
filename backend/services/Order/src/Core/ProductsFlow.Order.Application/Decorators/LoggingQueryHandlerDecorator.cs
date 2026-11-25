using System.Diagnostics;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Logging;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Order.Application.Decorators;

/// <summary>
/// Внешний декоратор структурированного логирования для <see cref="IQueryHandler{TQuery, TResponse}"/> через <c>[LoggerMessage]</c>.
/// </summary>
/// <typeparam name="TQuery">Тип запроса чтения.</typeparam>
/// <typeparam name="TResponse">Тип возвращаемой модели чтения.</typeparam>
/// <param name="inner">Внутренний декоратор или обработчик запроса.</param>
/// <param name="logger">Логгер категории запроса.</param>
public sealed class LoggingQueryHandlerDecorator<TQuery, TResponse>(
    IQueryHandler<TQuery, TResponse> inner,
    ILogger<LoggingQueryHandlerDecorator<TQuery, TResponse>> logger)
    : IQueryHandler<TQuery, TResponse>
    where TQuery : IQuery<TResponse>
{
    private static readonly string HandlerName = typeof(TQuery).Name;

    /// <inheritdoc />
    public async Task<Result<TResponse, DomainError>> Handle(TQuery query, CancellationToken cancellationToken)
    {
        var start = Stopwatch.GetTimestamp();
        OrderApplicationLog.Started(logger, "query", HandlerName);
        try
        {
            var result = await inner.Handle(query, cancellationToken);
            var elapsedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (result.IsSuccess)
            {
                OrderApplicationLog.Succeeded(logger, "query", HandlerName, elapsedMs);
            }
            else
            {
                OrderApplicationLog.Failed(
                    logger,
                    "query",
                    HandlerName,
                    result.Error.Code,
                    result.Error.Type.ToString(),
                    elapsedMs);
            }

            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            OrderApplicationLog.UnhandledException(
                logger,
                exception,
                "query",
                HandlerName,
                exception.GetType().Name,
                Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            throw;
        }
    }
}
