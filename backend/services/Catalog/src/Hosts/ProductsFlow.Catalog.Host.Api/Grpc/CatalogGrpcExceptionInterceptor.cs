using Grpc.Core;
using Grpc.Core.Interceptors;
using ProductsFlow.Catalog.Api.Http;

namespace ProductsFlow.Catalog.Api.Grpc;

/// <summary>
/// Глобальный gRPC-интерцептор Catalog: перехватывает отмену клиента (<see cref="StatusCode.Cancelled"/>),
/// пропускает доменные <see cref="RpcException"/> и экранирует неожиданные исключения без утечки внутренних деталей.
/// </summary>
public sealed class CatalogGrpcExceptionInterceptor(ILogger<CatalogGrpcExceptionInterceptor> logger) : Interceptor
{
    /// <inheritdoc />
    public override async Task<TResponse> UnaryServerHandler<TRequest, TResponse>(
        TRequest request,
        ServerCallContext context,
        UnaryServerMethod<TRequest, TResponse> continuation)
    {
        try
        {
            return await continuation(request, context);
        }
        catch (RpcException)
        {
            throw;
        }
        catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
        {
            throw new RpcException(new Status(StatusCode.Cancelled, "request_cancelled"));
        }
        catch (Exception exception)
        {
            CatalogApiLog.UnhandledGrpcException(logger, context.Method, exception);
            throw new RpcException(new Status(StatusCode.Internal, "internal_server_error"));
        }
    }
}
