using Microsoft.Extensions.Logging;

namespace ProductsFlow.Order.Application.Decorators;

/// <summary>
/// Высокопроизводительное структурированное логирование CQRS-конвейера Order через <see cref="LoggerMessageAttribute"/>
/// (0 боксинга, 0 аллокаций при отключённом уровне и без вывода чувствительных токенов).
/// </summary>
internal static partial class OrderApplicationLog
{
    [LoggerMessage(
        EventId = 4101,
        Level = LogLevel.Debug,
        Message = "Order CQRS {Kind} {Handler} started")]
    internal static partial void Started(ILogger logger, string kind, string handler);

    [LoggerMessage(
        EventId = 4102,
        Level = LogLevel.Information,
        Message = "Order CQRS {Kind} {Handler} succeeded in {ElapsedMs:F2} ms")]
    internal static partial void Succeeded(ILogger logger, string kind, string handler, double elapsedMs);

    [LoggerMessage(
        EventId = 4103,
        Level = LogLevel.Warning,
        Message = "Order CQRS {Kind} {Handler} failed with {ErrorCode} ({ErrorType}) in {ElapsedMs:F2} ms")]
    internal static partial void Failed(
        ILogger logger,
        string kind,
        string handler,
        string errorCode,
        string errorType,
        double elapsedMs);

    [LoggerMessage(
        EventId = 4104,
        Level = LogLevel.Error,
        Message = "Order CQRS {Kind} {Handler} threw {ExceptionType} in {ElapsedMs:F2} ms")]
    internal static partial void UnhandledException(
        ILogger logger,
        Exception exception,
        string kind,
        string handler,
        string exceptionType,
        double elapsedMs);
}
