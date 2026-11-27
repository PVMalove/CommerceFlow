namespace ProductsFlow.Catalog.Api.Http;

/// <summary>
/// Структурированное логирование транспортного слоя Catalog API (HTTP и gRPC) через <c>[LoggerMessage]</c>
/// (0 боксинга и строгий запрет на логирование токенов и тел запросов).
/// </summary>
internal static partial class CatalogApiLog
{
    [LoggerMessage(
        EventId = 6001,
        Level = LogLevel.Error,
        Message = "Unhandled HTTP exception in Catalog API for {Method} {Path}.")]
    internal static partial void 
        UnhandledHttpException(
        ILogger logger,
        string method,
        string path,
        Exception exception);

    [LoggerMessage(
        EventId = 6002,
        Level = LogLevel.Warning,
        Message = "Rejected invalid binary stream payload for {Method} {Path}: {Reason}.")]
    internal static partial void InvalidPayloadStream(
        ILogger logger,
        string method,
        string path,
        string reason);

    [LoggerMessage(
        EventId = 6003,
        Level = LogLevel.Error,
        Message = "Unhandled gRPC exception in Catalog API for method {GrpcMethod}.")]
    internal static partial void UnhandledGrpcException(
        ILogger logger,
        string grpcMethod,
        Exception exception);
}
