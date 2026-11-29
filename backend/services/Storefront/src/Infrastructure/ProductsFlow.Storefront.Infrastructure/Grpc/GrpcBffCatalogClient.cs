using Grpc.Core;
using Microsoft.Extensions.Options;
using ProductsFlow.Storefront.Application.Abstractions;
using ProductsFlow.Storefront.Infrastructure.Resilience;
using ProductsFlow.Catalog.Contracts.Grpc;
using ProductsFlow.Kernel.Platform.Resilience;

namespace ProductsFlow.Storefront.Infrastructure.Grpc;

/// <summary>
/// gRPC-клиент BFF к <c>CatalogReadService</c> (пулированный HTTP/2 канал, отдельный Circuit Breaker,
/// дедлайны по классу операции и 1 повтор идемпотентного чтения в рамках 5% бюджета).
/// </summary>
public sealed class GrpcBffCatalogClient : IBffCatalogClient
{
    private const string TenantHeader = "x-catalog-tenant";

    private readonly CatalogReadService.CatalogReadServiceClient client;
    private readonly IOptionsMonitor<BffGrpcClientOptions> optionsMonitor;
    private readonly BffGrpcCallExecutor executor;

    /// <summary>
    /// Создаёт клиент <c>CatalogReadService</c> поверх пулированного канала <see cref="BffGrpcChannelFactory"/>.
    /// </summary>
    public GrpcBffCatalogClient(
        BffGrpcChannelFactory channelFactory,
        IOptionsMonitor<BffGrpcClientOptions> optionsMonitor,
        TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(channelFactory);
        ArgumentNullException.ThrowIfNull(optionsMonitor);
        ArgumentNullException.ThrowIfNull(clock);

        this.optionsMonitor = optionsMonitor;
        var initial = optionsMonitor.CurrentValue;
        var channel = channelFactory.CreateChannel(initial.CatalogAddress);
        client = new CatalogReadService.CatalogReadServiceClient(channel);
        executor = new BffGrpcCallExecutor(
            new ProductsFlowCircuitBreaker(
                "bff-catalog-grpc",
                initial.CircuitBreakerFailureThreshold,
                TimeSpan.FromSeconds(initial.CircuitBreakerBreakSeconds),
                clock),
            new BffRetryBudget(initial.ReadRetryBudgetRatio, initial.ReadRetryBudgetMinRequests, clock: clock),
            clock);
    }

    /// <inheritdoc />
    public Task<ListProductCardsResponse> ListProductCardsAsync(
        ListProductCardsRequest request,
        string tenantId,
        CancellationToken cancellationToken)
    {
        var timeout = TimeSpan.FromMilliseconds(optionsMonitor.CurrentValue.FastReadRpcTimeoutMs);
        return executor.ExecuteReadAsync(
            callOptions => client.ListProductCardsAsync(request, callOptions).ResponseAsync,
            CreateHeaders(tenantId),
            timeout,
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<ProductCard> GetProductCardAsync(
        GetProductCardRequest request,
        string tenantId,
        CancellationToken cancellationToken)
    {
        var timeout = TimeSpan.FromMilliseconds(optionsMonitor.CurrentValue.FastReadRpcTimeoutMs);
        return executor.ExecuteReadAsync(
            callOptions => client.GetProductCardAsync(request, callOptions).ResponseAsync,
            CreateHeaders(tenantId),
            timeout,
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<SearchProductsResponse> SearchProductsAsync(
        SearchProductsRequest request,
        string tenantId,
        CancellationToken cancellationToken)
    {
        var timeout = TimeSpan.FromMilliseconds(optionsMonitor.CurrentValue.SearchAndProfileRpcTimeoutMs);
        return executor.ExecuteReadAsync(
            callOptions => client.SearchProductsAsync(request, callOptions).ResponseAsync,
            CreateHeaders(tenantId),
            timeout,
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<BatchGetCartProductsResponse> BatchGetCartProductsAsync(
        BatchGetCartProductsRequest request,
        string tenantId,
        CancellationToken cancellationToken)
    {
        var timeout = TimeSpan.FromMilliseconds(optionsMonitor.CurrentValue.FastReadRpcTimeoutMs);
        return executor.ExecuteReadAsync(
            callOptions => client.BatchGetCartProductsAsync(request, callOptions).ResponseAsync,
            CreateHeaders(tenantId),
            timeout,
            cancellationToken);
    }

    private static Metadata CreateHeaders(string tenantId)
    {
        var metadata = new Metadata();
        if (!string.IsNullOrWhiteSpace(tenantId))
        {
            metadata.Add(TenantHeader, tenantId.Trim());
        }

        return metadata;
    }
}
