using System.Diagnostics;
using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Catalog.Application.Decorators;

/// <summary>
/// Декоратор сбора метрик длительности и исходов для <see cref="ICommandHandler{TCommand, TResponse}"/>.
/// </summary>
/// <typeparam name="TCommand">Тип команды.</typeparam>
/// <typeparam name="TResponse">Тип результата команды.</typeparam>
/// <param name="inner">Декорируемый обработчик.</param>
/// <param name="metrics">Синглтон метрик CQRS.</param>
public sealed class MetricsCommandHandlerDecorator<TCommand, TResponse>(
    ICommandHandler<TCommand, TResponse> inner,
    CatalogApplicationMetrics metrics)
    : ICommandHandler<TCommand, TResponse>
    where TCommand : ICommand<TResponse>
{
    private static readonly string HandlerName = typeof(TCommand).Name;

    /// <inheritdoc />
    public async Task<Result<TResponse, DomainError>> Handle(TCommand command, CancellationToken cancellationToken)
    {
        var start = Stopwatch.GetTimestamp();
        try
        {
            var result = await inner.Handle(command, cancellationToken);
            var elapsedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (result.IsSuccess)
            {
                metrics.Record(HandlerName, "command", "success", "none", elapsedMs);
            }
            else
            {
                metrics.Record(HandlerName, "command", "failure", result.Error.Type.ToString(), elapsedMs);
            }

            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            metrics.Record(HandlerName, "command", "cancelled", "cancelled",
                Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            throw;
        }
        catch (Exception)
        {
            metrics.Record(HandlerName, "command", "exception", "unhandled",
                Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            throw;
        }
    }
}
