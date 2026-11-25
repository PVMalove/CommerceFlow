using System.Diagnostics;
using CSharpFunctionalExtensions;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Order.Application.Decorators;

/// <summary>
/// Декоратор сбора метрик длительности и исходов для <see cref="ICommandHandler{TCommand}"/>.
/// </summary>
/// <typeparam name="TCommand">Тип команды без возвращаемого тела.</typeparam>
/// <param name="inner">Декорируемый обработчик.</param>
/// <param name="metrics">Синглтон метрик CQRS Order.</param>
public sealed class MetricsUnitCommandHandlerDecorator<TCommand>(
    ICommandHandler<TCommand> inner,
    OrderApplicationMetrics metrics)
    : ICommandHandler<TCommand>
    where TCommand : ICommand
{
    private static readonly string HandlerName = typeof(TCommand).Name;

    /// <inheritdoc />
    public async Task<UnitResult<DomainError>> Handle(TCommand command, CancellationToken cancellationToken)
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
