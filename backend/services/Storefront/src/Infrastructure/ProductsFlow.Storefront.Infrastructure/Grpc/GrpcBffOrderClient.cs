using Grpc.Core;
using Microsoft.Extensions.Options;
using ProductsFlow.Storefront.Application.Abstractions;
using ProductsFlow.Storefront.Infrastructure.Resilience;
using ProductsFlow.Kernel.Platform.Resilience;
using ProductsFlow.Order.Contracts.Grpc;
using ProtoOrder = ProductsFlow.Order.Contracts.Grpc.Order;

namespace ProductsFlow.Storefront.Infrastructure.Grpc;

/// <summary>
/// gRPC-клиент BFF к <c>OrderCustomerService</c>.
/// Идемпотентные чтения (<c>GetCart</c>, <c>GetOrder</c>, <c>GetCheckoutResult</c>) используют 5% бюджет повторов;
/// котировка, мутации корзины, <c>Checkout</c> и <c>CancelOrder</c> не имеют автоматических повторов.
/// </summary>
public sealed class GrpcBffOrderClient : IBffOrderClient
{
    private const string AuthorizationHeader = "authorization";
    private const string TenantHeader = "x-catalog-tenant";

    private readonly OrderCustomerService.OrderCustomerServiceClient client;
    private readonly IOptionsMonitor<BffGrpcClientOptions> optionsMonitor;
    private readonly BffGrpcCallExecutor executor;

    /// <summary>
    /// Создаёт клиент <c>OrderCustomerService</c> поверх пулированного канала <see cref="BffGrpcChannelFactory"/>.
    /// </summary>
    public GrpcBffOrderClient(
        BffGrpcChannelFactory channelFactory,
        IOptionsMonitor<BffGrpcClientOptions> optionsMonitor,
        TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(channelFactory);
        ArgumentNullException.ThrowIfNull(optionsMonitor);
        ArgumentNullException.ThrowIfNull(clock);

        this.optionsMonitor = optionsMonitor;
        var initial = optionsMonitor.CurrentValue;
        var channel = channelFactory.CreateChannel(initial.OrderAddress);
        client = new OrderCustomerService.OrderCustomerServiceClient(channel);
        executor = new BffGrpcCallExecutor(
            new ProductsFlowCircuitBreaker(
                "bff-order-grpc",
                initial.CircuitBreakerFailureThreshold,
                TimeSpan.FromSeconds(initial.CircuitBreakerBreakSeconds),
                clock),
            new BffRetryBudget(initial.ReadRetryBudgetRatio, initial.ReadRetryBudgetMinRequests, clock: clock),
            clock);
    }

    /// <inheritdoc />
    public Task<Cart> GetCartAsync(string orderBearerToken, string tenantId, CancellationToken cancellationToken) =>
        executor.ExecuteReadAsync(
            callOptions => client.GetCartAsync(new GetCartRequest(), callOptions).ResponseAsync,
            CreateHeaders(orderBearerToken, tenantId),
            TimeSpan.FromMilliseconds(optionsMonitor.CurrentValue.FastReadRpcTimeoutMs),
            cancellationToken);

    /// <inheritdoc />
    public Task<Cart> AddCartLineAsync(
        AddCartLineRequest request,
        string orderBearerToken,
        string tenantId,
        CancellationToken cancellationToken) =>
        executor.ExecuteWriteAsync(
            callOptions => client.AddCartLineAsync(request, callOptions).ResponseAsync,
            CreateHeaders(orderBearerToken, tenantId),
            TimeSpan.FromMilliseconds(optionsMonitor.CurrentValue.MutationAndQuoteRpcTimeoutMs),
            cancellationToken);

    /// <inheritdoc />
    public Task<Cart> UpdateCartLineQuantityAsync(
        UpdateCartLineQuantityRequest request,
        string orderBearerToken,
        string tenantId,
        CancellationToken cancellationToken) =>
        executor.ExecuteWriteAsync(
            callOptions => client.UpdateCartLineQuantityAsync(request, callOptions).ResponseAsync,
            CreateHeaders(orderBearerToken, tenantId),
            TimeSpan.FromMilliseconds(optionsMonitor.CurrentValue.MutationAndQuoteRpcTimeoutMs),
            cancellationToken);

    /// <inheritdoc />
    public async Task RemoveCartLineAsync(
        RemoveCartLineRequest request,
        string orderBearerToken,
        string tenantId,
        CancellationToken cancellationToken)
    {
        _ = await executor.ExecuteWriteAsync(
            callOptions => client.RemoveCartLineAsync(request, callOptions).ResponseAsync,
            CreateHeaders(orderBearerToken, tenantId),
            TimeSpan.FromMilliseconds(optionsMonitor.CurrentValue.MutationAndQuoteRpcTimeoutMs),
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<CheckoutQuote> GetCheckoutQuoteAsync(
        GetCheckoutQuoteRequest request,
        string orderBearerToken,
        string tenantId,
        CancellationToken cancellationToken) =>
        executor.ExecuteWriteAsync(
            callOptions => client.GetCheckoutQuoteAsync(request, callOptions).ResponseAsync,
            CreateHeaders(orderBearerToken, tenantId),
            TimeSpan.FromMilliseconds(optionsMonitor.CurrentValue.MutationAndQuoteRpcTimeoutMs),
            cancellationToken);

    /// <inheritdoc />
    public Task<CheckoutResponse> CheckoutAsync(
        CheckoutRequest request,
        string orderBearerToken,
        string tenantId,
        CancellationToken cancellationToken) =>
        executor.ExecuteWriteAsync(
            callOptions => client.CheckoutAsync(request, callOptions).ResponseAsync,
            CreateHeaders(orderBearerToken, tenantId),
            TimeSpan.FromMilliseconds(optionsMonitor.CurrentValue.CheckoutRpcTimeoutMs),
            cancellationToken);

    /// <inheritdoc />
    public Task<ProtoOrder> GetCheckoutResultAsync(
        GetCheckoutResultRequest request,
        string orderBearerToken,
        string tenantId,
        CancellationToken cancellationToken) =>
        executor.ExecuteReadAsync(
            callOptions => client.GetCheckoutResultAsync(request, callOptions).ResponseAsync,
            CreateHeaders(orderBearerToken, tenantId),
            TimeSpan.FromMilliseconds(optionsMonitor.CurrentValue.FastReadRpcTimeoutMs),
            cancellationToken);

    /// <inheritdoc />
    public Task<ProtoOrder> GetOrderAsync(
        GetOrderRequest request,
        string orderBearerToken,
        string tenantId,
        CancellationToken cancellationToken) =>
        executor.ExecuteReadAsync(
            callOptions => client.GetOrderAsync(request, callOptions).ResponseAsync,
            CreateHeaders(orderBearerToken, tenantId),
            TimeSpan.FromMilliseconds(optionsMonitor.CurrentValue.FastReadRpcTimeoutMs),
            cancellationToken);

    /// <inheritdoc />
    public Task<ProtoOrder> CancelOrderAsync(
        CancelOrderRequest request,
        string orderBearerToken,
        string tenantId,
        CancellationToken cancellationToken) =>
        executor.ExecuteWriteAsync(
            callOptions => client.CancelOrderAsync(request, callOptions).ResponseAsync,
            CreateHeaders(orderBearerToken, tenantId),
            TimeSpan.FromMilliseconds(optionsMonitor.CurrentValue.MutationAndQuoteRpcTimeoutMs),
            cancellationToken);

    private static Metadata CreateHeaders(string orderBearerToken, string tenantId)
    {
        var metadata = new Metadata
        {
            { AuthorizationHeader, $"Bearer {orderBearerToken}" }
        };

        if (!string.IsNullOrWhiteSpace(tenantId))
        {
            metadata.Add(TenantHeader, tenantId.Trim());
        }

        return metadata;
    }
}
