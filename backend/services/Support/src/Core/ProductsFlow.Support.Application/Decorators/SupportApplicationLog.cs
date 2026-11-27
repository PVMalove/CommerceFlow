using Microsoft.Extensions.Logging;

namespace ProductsFlow.Support.Application.Decorators;

/// <summary>
/// Структурированные журналы прикладного CQRS-конвейера Support через <c>[LoggerMessage]</c> (0 боксинга).
/// </summary>
internal static partial class SupportApplicationLog
{
    [LoggerMessage(
        EventId = 7101,
        Level = LogLevel.Information,
        Message = "Support CQRS {Kind} {Handler} succeeded in {ElapsedMs:F2} ms")]
    internal static partial void Succeeded(ILogger logger, string kind, string handler, double elapsedMs);

    [LoggerMessage(
        EventId = 7102,
        Level = LogLevel.Warning,
        Message = "Support CQRS {Kind} {Handler} failed with {ErrorType}/{ErrorCode} in {ElapsedMs:F2} ms")]
    internal static partial void Failed(ILogger logger, string kind, string handler, string errorType, string errorCode, double elapsedMs);

    [LoggerMessage(
        EventId = 7103,
        Level = LogLevel.Information,
        Message = "Support CQRS {Kind} {Handler} cancelled after {ElapsedMs:F2} ms")]
    internal static partial void Cancelled(ILogger logger, string kind, string handler, double elapsedMs);

    [LoggerMessage(
        EventId = 7104,
        Level = LogLevel.Error,
        Message = "Support CQRS {Kind} {Handler} threw an unhandled exception after {ElapsedMs:F2} ms")]
    internal static partial void UnhandledException(ILogger logger, Exception exception, string kind, string handler, double elapsedMs);
}
