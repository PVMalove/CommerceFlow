using System.Diagnostics;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Logging;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Catalog.Application.Decorators;

/// <summary>
/// Внешний декоратор структурированного логирования для <see cref="ICommandHandler{TCommand, TResponse}"/> через <c>[LoggerMessage]</c>.
/// </summary>
/// <typeparam name="TCommand">Тип команды.</typeparam>
/// <typeparam name="TResponse">Тип результата команды.</typeparam>
/// <param name="inner">Внутренний декоратор или обработчик.</param>
/// <param name="logger">Логгер категории команды.</param>
public sealed class LoggingCommandHandlerDecorator<TCommand, TResponse>(
    ICommandHandler<TCommand, TResponse> inner,
    ILogger<LoggingCommandHandlerDecorator<TCommand, TResponse>> logger)
    : ICommandHandler<TCommand, TResponse>
    where TCommand : ICommand<TResponse>
{
    private static readonly string HandlerName = typeof(TCommand).Name;

    /// <inheritdoc />
    public async Task<Result<TResponse, DomainError>> Handle(TCommand command, CancellationToken cancellationToken)
    {
        var start = Stopwatch.GetTimestamp();
        CatalogApplicationLog.Started(logger, "command", HandlerName);
        try
        {
            var result = await inner.Handle(command, cancellationToken);
            var elapsedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (result.IsSuccess)
            {
                CatalogApplicationLog.Succeeded(logger, "command", HandlerName, elapsedMs);
            }
            else
            {
                CatalogApplicationLog.Failed(
                    logger,
                    "command",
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
            CatalogApplicationLog.UnhandledException(
                logger,
                exception,
                "command",
                HandlerName,
                exception.GetType().Name,
                Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            throw;
        }
    }
}
