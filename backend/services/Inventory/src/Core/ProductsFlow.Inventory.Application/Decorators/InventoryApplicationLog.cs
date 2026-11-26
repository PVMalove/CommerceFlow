using Microsoft.Extensions.Logging;

namespace ProductsFlow.Inventory.Application.Decorators;

/// <summary>
/// Структурированные журналы прикладного CQRS-конвейера Inventory через <c>[LoggerMessage]</c> (0 боксинга).
/// </summary>
internal static partial class InventoryApplicationLog
{
    [LoggerMessage(
        EventId = 6101,
        Level = LogLevel.Information,
        Message = "Inventory CQRS {Kind} {Handler} succeeded in {ElapsedMs:F2} ms")]
    internal static partial void Succeeded(ILogger logger, string kind, string handler, double elapsedMs);

    [LoggerMessage(
        EventId = 6102,
        Level = LogLevel.Warning,
        Message = "Inventory CQRS {Kind} {Handler} failed with {ErrorType}/{ErrorCode} in {ElapsedMs:F2} ms")]
    internal static partial void Failed(ILogger logger, string kind, string handler, string errorType, string errorCode, double elapsedMs);

    [LoggerMessage(
        EventId = 6103,
        Level = LogLevel.Information,
        Message = "Inventory CQRS {Kind} {Handler} cancelled after {ElapsedMs:F2} ms")]
    internal static partial void Cancelled(ILogger logger, string kind, string handler, double elapsedMs);

    [LoggerMessage(
        EventId = 6104,
        Level = LogLevel.Error,
        Message = "Inventory CQRS {Kind} {Handler} threw an unhandled exception after {ElapsedMs:F2} ms")]
    internal static partial void UnhandledException(ILogger logger, Exception exception, string kind, string handler, double elapsedMs);
}
