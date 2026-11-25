using System.Diagnostics;
using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Order.Application.Decorators;

/// <summary>
/// Декоратор сбора метрик длительности и исходов для <see cref="IQueryHandler{TQuery, TResponse}"/>.
/// </summary>
/// <typeparam name="TQuery">Тип запроса чтения.</typeparam>
/// <typeparam name="TResponse">Тип возвращаемой модели чтения.</typeparam>
/// <param name="inner">Декорируемый обработчик запроса.</param>
/// <param name="metrics">Синглтон метрик CQRS Order.</param>
public sealed class MetricsQueryHandlerDecorator<TQuery, TResponse>(
    IQueryHandler<TQuery, TResponse> inner,
    OrderApplicationMetrics metrics)
    : IQueryHandler<TQuery, TResponse>
    where TQuery : IQuery<TResponse>
{
    private static readonly string HandlerName = typeof(TQuery).Name;

    /// <inheritdoc />
    public async Task<Result<TResponse, DomainError>> Handle(TQuery query, CancellationToken cancellationToken)
    {
        var start = Stopwatch.GetTimestamp();
        try
        {
            var result = await inner.Handle(query, cancellationToken);
            var elapsedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (result.IsSuccess)
            {
                metrics.Record(HandlerName, "query", "success", "none", elapsedMs);
            }
            else
            {
                metrics.Record(HandlerName, "query", "failure", result.Error.Type.ToString(), elapsedMs);
            }

            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            metrics.Record(HandlerName, "query", "cancelled", "cancelled",
                Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            throw;
        }
        catch (Exception)
        {
            metrics.Record(HandlerName, "query", "exception", "unhandled",
                Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            throw;
        }
    }
}
