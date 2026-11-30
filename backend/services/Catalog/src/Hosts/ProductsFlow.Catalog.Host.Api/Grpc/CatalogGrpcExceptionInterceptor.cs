using Grpc.Core;
using ProductsFlow.Catalog.Application.Authorization;
using ProductsFlow.Catalog.Application.Errors;
using ProductsFlow.Catalog.Domain.UnitOfWork;
using Grpc.Core.Interceptors;
using ProductsFlow.Catalog.Api.Http;

namespace ProductsFlow.Catalog.Api.Grpc;

/// <summary>
/// Глобальный gRPC-интерцептор Catalog: перехватывает отмену клиента (<see cref="StatusCode.Cancelled"/>),
/// пропускает доменные <see cref="RpcException"/> и экранирует неожиданные исключения без утечки внутренних деталей.
/// </summary>
/// <param name="logger">Журнал ошибок транспорта.</param>
/// <param name="tenantStore">Реестр членства, подключённый к write-БД.</param>
public sealed class CatalogGrpcExceptionInterceptor(
    ILogger<CatalogGrpcExceptionInterceptor> logger,
    ICatalogTenantStore? tenantStore = null) : Interceptor
{
    /// <inheritdoc />
    public override async Task<TResponse> UnaryServerHandler<TRequest, TResponse>(
        TRequest request,
        ServerCallContext context,
        UnaryServerMethod<TRequest, TResponse> continuation)
    {
        try
        {
            if (tenantStore is not null)
            {
                var http = context.GetHttpContext();
                var tenant = http.RequestServices.GetRequiredService<CatalogRequestTenant>();
                var status = await CatalogTenantBoundary.BindAsync(http, tenantStore, tenant);
                switch (status)
                {
                    case StatusCodes.Status400BadRequest:
                        throw new RpcException(new Status(StatusCode.InvalidArgument, "invalid_catalog_tenant"));
                    case StatusCodes.Status401Unauthorized:
                        throw new RpcException(new Status(StatusCode.Unauthenticated, "unauthenticated"));
                    case StatusCodes.Status403Forbidden:
                        throw new RpcException(new Status(StatusCode.PermissionDenied, "tenant_access_denied"));
                }
            }

            return await continuation(request, context);
        }
        catch (RpcException)
        {
            throw;
        }
        catch (CatalogTenantAccessDeniedException)
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, "tenant_access_denied"));
        }
        catch (CatalogShardNotAssignedException)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "catalog_tenant_shard_unassigned"));
        }
        catch (CatalogCapacityExceededException)
        {
            throw new RpcException(new Status(StatusCode.Unavailable, "catalog_capacity_exceeded"));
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
