using System.Diagnostics;
using CSharpFunctionalExtensions;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.Extensions.Logging;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Validation;

namespace ProductsFlow.Support.Application.Decorators;

/// <summary>
/// Декоратор валидации <see cref="ICommandHandler{TCommand, TResponse}"/> поверх <c>Singleton</c> <see cref="IValidator{T}"/>.
/// </summary>
internal sealed class ValidationCommandHandlerDecorator<TCommand, TResponse>(
    ICommandHandler<TCommand, TResponse> inner,
    IEnumerable<IValidator<TCommand>> validators)
    : ICommandHandler<TCommand, TResponse>
    where TCommand : ICommand<TResponse>
{
    private readonly IValidator<TCommand>[] validatorArray = validators as IValidator<TCommand>[] ?? validators.ToArray();

    public Task<Result<TResponse, DomainError>> Handle(TCommand command, CancellationToken cancellationToken)
    {
        if (SupportValidationHelper.TryValidate(command, this.validatorArray, out var error))
        {
            return Task.FromResult(Result.Failure<TResponse, DomainError>(error!));
        }

        return inner.Handle(command, cancellationToken);
    }
}

/// <summary>
/// Декоратор валидации <see cref="ICommandHandler{TCommand}"/> поверх <c>Singleton</c> <see cref="IValidator{T}"/>.
/// </summary>
internal sealed class ValidationUnitCommandHandlerDecorator<TCommand>(
    ICommandHandler<TCommand> inner,
    IEnumerable<IValidator<TCommand>> validators)
    : ICommandHandler<TCommand>
    where TCommand : ICommand
{
    private readonly IValidator<TCommand>[] validatorArray = validators as IValidator<TCommand>[] ?? validators.ToArray();

    public Task<UnitResult<DomainError>> Handle(TCommand command, CancellationToken cancellationToken)
    {
        if (SupportValidationHelper.TryValidate(command, this.validatorArray, out var error))
        {
            return Task.FromResult(UnitResult.Failure(error!));
        }

        return inner.Handle(command, cancellationToken);
    }
}

/// <summary>
/// Декоратор валидации <see cref="IQueryHandler{TQuery, TResponse}"/> поверх <c>Singleton</c> <see cref="IValidator{T}"/>.
/// </summary>
internal sealed class ValidationQueryHandlerDecorator<TQuery, TResponse>(
    IQueryHandler<TQuery, TResponse> inner,
    IEnumerable<IValidator<TQuery>> validators)
    : IQueryHandler<TQuery, TResponse>
    where TQuery : IQuery<TResponse>
{
    private readonly IValidator<TQuery>[] validatorArray = validators as IValidator<TQuery>[] ?? validators.ToArray();

    public Task<Result<TResponse, DomainError>> Handle(TQuery query, CancellationToken cancellationToken)
    {
        if (SupportValidationHelper.TryValidate(query, this.validatorArray, out var error))
        {
            return Task.FromResult(Result.Failure<TResponse, DomainError>(error!));
        }

        return inner.Handle(query, cancellationToken);
    }
}

/// <summary>
/// Декоратор метрик <see cref="SupportApplicationMetrics"/> для команд с результатом.
/// </summary>
internal sealed class MetricsCommandHandlerDecorator<TCommand, TResponse>(
    ICommandHandler<TCommand, TResponse> inner,
    SupportApplicationMetrics metrics)
    : ICommandHandler<TCommand, TResponse>
    where TCommand : ICommand<TResponse>
{
    private static readonly string HandlerName = typeof(TCommand).Name;

    public async Task<Result<TResponse, DomainError>> Handle(TCommand command, CancellationToken cancellationToken)
    {
        var start = Stopwatch.GetTimestamp();
        try
        {
            var result = await inner.Handle(command, cancellationToken);
            var elapsedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            metrics.Record(HandlerName, "command", result.IsSuccess ? "success" : "failure",
                result.IsSuccess ? "none" : result.Error.Type.ToString(), elapsedMs);
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            metrics.Record(HandlerName, "command", "cancelled", "cancelled", Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            throw;
        }
        catch (Exception)
        {
            metrics.Record(HandlerName, "command", "exception", "exception", Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            throw;
        }
    }
}

/// <summary>
/// Декоратор метрик <see cref="SupportApplicationMetrics"/> для команд без результата.
/// </summary>
internal sealed class MetricsUnitCommandHandlerDecorator<TCommand>(
    ICommandHandler<TCommand> inner,
    SupportApplicationMetrics metrics)
    : ICommandHandler<TCommand>
    where TCommand : ICommand
{
    private static readonly string HandlerName = typeof(TCommand).Name;

    public async Task<UnitResult<DomainError>> Handle(TCommand command, CancellationToken cancellationToken)
    {
        var start = Stopwatch.GetTimestamp();
        try
        {
            var result = await inner.Handle(command, cancellationToken);
            var elapsedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            metrics.Record(HandlerName, "command", result.IsSuccess ? "success" : "failure",
                result.IsSuccess ? "none" : result.Error.Type.ToString(), elapsedMs);
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            metrics.Record(HandlerName, "command", "cancelled", "cancelled", Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            throw;
        }
        catch (Exception)
        {
            metrics.Record(HandlerName, "command", "exception", "exception", Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            throw;
        }
    }
}

/// <summary>
/// Декоратор метрик <see cref="SupportApplicationMetrics"/> для CQRS-запросов.
/// </summary>
internal sealed class MetricsQueryHandlerDecorator<TQuery, TResponse>(
    IQueryHandler<TQuery, TResponse> inner,
    SupportApplicationMetrics metrics)
    : IQueryHandler<TQuery, TResponse>
    where TQuery : IQuery<TResponse>
{
    private static readonly string HandlerName = typeof(TQuery).Name;

    public async Task<Result<TResponse, DomainError>> Handle(TQuery query, CancellationToken cancellationToken)
    {
        var start = Stopwatch.GetTimestamp();
        try
        {
            var result = await inner.Handle(query, cancellationToken);
            var elapsedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            metrics.Record(HandlerName, "query", result.IsSuccess ? "success" : "failure",
                result.IsSuccess ? "none" : result.Error.Type.ToString(), elapsedMs);
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            metrics.Record(HandlerName, "query", "cancelled", "cancelled", Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            throw;
        }
        catch (Exception)
        {
            metrics.Record(HandlerName, "query", "exception", "exception", Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            throw;
        }
    }
}

/// <summary>
/// Декоратор структурированного логирования <see cref="SupportApplicationLog"/> для команд с результатом.
/// </summary>
internal sealed class LoggingCommandHandlerDecorator<TCommand, TResponse>(
    ICommandHandler<TCommand, TResponse> inner,
    ILogger<LoggingCommandHandlerDecorator<TCommand, TResponse>> logger)
    : ICommandHandler<TCommand, TResponse>
    where TCommand : ICommand<TResponse>
{
    private static readonly string HandlerName = typeof(TCommand).Name;

    public async Task<Result<TResponse, DomainError>> Handle(TCommand command, CancellationToken cancellationToken)
    {
        var start = Stopwatch.GetTimestamp();
        try
        {
            var result = await inner.Handle(command, cancellationToken);
            var elapsedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (result.IsSuccess)
            {
                SupportApplicationLog.Succeeded(logger, "command", HandlerName, elapsedMs);
            }
            else
            {
                SupportApplicationLog.Failed(logger, "command", HandlerName, result.Error.Type.ToString(), result.Error.Code, elapsedMs);
            }

            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            SupportApplicationLog.Cancelled(logger, "command", HandlerName, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            throw;
        }
        catch (Exception exception)
        {
            SupportApplicationLog.UnhandledException(logger, exception, "command", HandlerName, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            throw;
        }
    }
}

/// <summary>
/// Декоратор структурированного логирования для команд без результата.
/// </summary>
internal sealed class LoggingUnitCommandHandlerDecorator<TCommand>(
    ICommandHandler<TCommand> inner,
    ILogger<LoggingUnitCommandHandlerDecorator<TCommand>> logger)
    : ICommandHandler<TCommand>
    where TCommand : ICommand
{
    private static readonly string HandlerName = typeof(TCommand).Name;

    public async Task<UnitResult<DomainError>> Handle(TCommand command, CancellationToken cancellationToken)
    {
        var start = Stopwatch.GetTimestamp();
        try
        {
            var result = await inner.Handle(command, cancellationToken);
            var elapsedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (result.IsSuccess)
            {
                SupportApplicationLog.Succeeded(logger, "command", HandlerName, elapsedMs);
            }
            else
            {
                SupportApplicationLog.Failed(logger, "command", HandlerName, result.Error.Type.ToString(), result.Error.Code, elapsedMs);
            }

            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            SupportApplicationLog.Cancelled(logger, "command", HandlerName, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            throw;
        }
        catch (Exception exception)
        {
            SupportApplicationLog.UnhandledException(logger, exception, "command", HandlerName, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            throw;
        }
    }
}

/// <summary>
/// Декоратор структурированного логирования для CQRS-запросов.
/// </summary>
internal sealed class LoggingQueryHandlerDecorator<TQuery, TResponse>(
    IQueryHandler<TQuery, TResponse> inner,
    ILogger<LoggingQueryHandlerDecorator<TQuery, TResponse>> logger)
    : IQueryHandler<TQuery, TResponse>
    where TQuery : IQuery<TResponse>
{
    private static readonly string HandlerName = typeof(TQuery).Name;

    public async Task<Result<TResponse, DomainError>> Handle(TQuery query, CancellationToken cancellationToken)
    {
        var start = Stopwatch.GetTimestamp();
        try
        {
            var result = await inner.Handle(query, cancellationToken);
            var elapsedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (result.IsSuccess)
            {
                SupportApplicationLog.Succeeded(logger, "query", HandlerName, elapsedMs);
            }
            else
            {
                SupportApplicationLog.Failed(logger, "query", HandlerName, result.Error.Type.ToString(), result.Error.Code, elapsedMs);
            }

            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            SupportApplicationLog.Cancelled(logger, "query", HandlerName, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            throw;
        }
        catch (Exception exception)
        {
            SupportApplicationLog.UnhandledException(logger, exception, "query", HandlerName, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            throw;
        }
    }
}

internal static class SupportValidationHelper
{
    internal static bool TryValidate<TRequest>(TRequest request, IValidator<TRequest>[] validators, out DomainError? error)
    {
        error = null;
        if (validators.Length == 0)
        {
            return false;
        }

        List<ValidationFailure>? failures = null;
        for (var i = 0; i < validators.Length; i++)
        {
            var result = validators[i].Validate(request);
            if (!result.IsValid)
            {
                failures ??= [];
                failures.AddRange(result.Errors);
            }
        }

        if (failures is null || failures.Count == 0)
        {
            return false;
        }

        error = FluentValidationResultMapper.ToDomainError(failures);
        return true;
    }
}
