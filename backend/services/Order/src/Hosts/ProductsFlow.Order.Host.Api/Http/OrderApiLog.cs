using Microsoft.Extensions.Logging;

namespace ProductsFlow.Order.Host.Api.Http;

/// <summary>
/// Структурированное логирование транспортного слоя Order API через <see cref="LoggerMessage"/>
/// (без аллокаций боксинга и без записи токенов и тел запросов).
/// </summary>
internal static class OrderApiLog
{
    private static readonly Action<ILogger, string, string, Exception?> unhandledHttpException =
        LoggerMessage.Define<string, string>(
            LogLevel.Error,
            new EventId(7001, nameof(UnhandledHttpException)),
            "Unhandled HTTP exception in Order API for {Method} {Path}.",
            new LogDefineOptions { SkipEnabledCheck = true });

    internal static void UnhandledHttpException(
        ILogger logger,
        string method,
        string path,
        Exception exception)
    {
        if (logger.IsEnabled(LogLevel.Error))
        {
            unhandledHttpException(logger, method, path, exception);
        }
    }
}
