using Microsoft.Extensions.Logging;

namespace ProductsFlow.Catalog.Application.Decorators;

/// <summary>
/// Генератор высокопроизводительных структурированных логов CQRS-конвейера через <see cref="LoggerMessageAttribute"/>
/// (0 боксинга и 0 аллокаций при отключённом уровне логирования).
/// </summary>
internal static partial class CatalogApplicationLog
{
    [LoggerMessage(
        EventId = 3101,
        Level = LogLevel.Debug,
        Message = "CQRS {Kind} {Handler} started")]
    internal static partial void Started(ILogger logger, string kind, string handler);

    [LoggerMessage(
        EventId = 3102,
        Level = LogLevel.Information,
        Message = "CQRS {Kind} {Handler} succeeded in {ElapsedMs:F2} ms")]
    internal static partial void Succeeded(ILogger logger, string kind, string handler, double elapsedMs);

    [LoggerMessage(
        EventId = 3103,
        Level = LogLevel.Warning,
        Message = "CQRS {Kind} {Handler} failed with {ErrorCode} ({ErrorType}) in {ElapsedMs:F2} ms")]
    internal static partial void Failed(
        ILogger logger,
        string kind,
        string handler,
        string errorCode,
        string errorType,
        double elapsedMs);

    [LoggerMessage(
        EventId = 3104,
        Level = LogLevel.Error,
        Message = "CQRS {Kind} {Handler} threw {ExceptionType} in {ElapsedMs:F2} ms")]
    internal static partial void UnhandledException(
        ILogger logger,
        Exception exception,
        string kind,
        string handler,
        string exceptionType,
        double elapsedMs);
}
