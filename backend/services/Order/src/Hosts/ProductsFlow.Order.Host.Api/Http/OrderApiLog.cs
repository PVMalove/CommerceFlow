namespace ProductsFlow.Order.Host.Api.Http;

/// <summary>
/// Структурированное логирование транспортного слоя Order API через <c>[LoggerMessage]</c>
/// (без аллокаций боксинга и без записи токенов и тел запросов).
/// </summary>
internal static partial class OrderApiLog
{
    [LoggerMessage(
        EventId = 7001,
        Level = LogLevel.Error,
        Message = "Unhandled HTTP exception in Order API for {Method} {Path}.")]
    internal static partial void UnhandledHttpException(
        ILogger logger,
        string method,
        string path,
        Exception exception);
}
