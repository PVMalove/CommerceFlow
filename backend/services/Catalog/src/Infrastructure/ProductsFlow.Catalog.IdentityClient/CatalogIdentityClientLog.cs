using Microsoft.Extensions.Logging;

namespace ProductsFlow.Catalog.IdentityClient;

/// <summary>
/// Высокопроизводительное структурированное логирование сбоев <c>Identity</c> через <c>[LoggerMessage]</c>
/// (0 боксинга и строгий запрет на запись bearer-токенов и тел ответов в журналы).
/// </summary>
internal static partial class CatalogIdentityClientLog
{
    [LoggerMessage(
        EventId = 5001,
        Level = LogLevel.Warning,
        Message = "Identity service returned unexpected HTTP status {StatusCode} for /api/v1/users/me.")]
    internal static partial void UnexpectedStatus(ILogger logger, int statusCode);

    [LoggerMessage(
        EventId = 5002,
        Level = LogLevel.Warning,
        Message = "Identity service request failed with {ExceptionType}. Returning IDENTITY_UNAVAILABLE.")]
    internal static partial void TransportFailed(ILogger logger, string exceptionType, Exception? exception);

    [LoggerMessage(
        EventId = 5003,
        Level = LogLevel.Warning,
        Message = "Identity service returned a malformed user profile payload. Returning IDENTITY_UNAVAILABLE.")]
    internal static partial void MalformedPayload(ILogger logger);
}
