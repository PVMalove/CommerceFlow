using CSharpFunctionalExtensions;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.Extensions.Options;
using ProductsFlow.Catalog.Contracts.Grpc;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Order.Application.Abstractions;
using ProductsFlow.Order.Application.Checkout;

namespace ProductsFlow.Order.CatalogClient;

/// <summary>
/// Высокопроизводительный HTTP/2 gRPC-клиент <see cref="CatalogQuoteService"/> для пакетного получения
/// авторитетных котировок Catalog за один сетевой roundtrip.
/// </summary>
public sealed class GrpcCheckoutQuoteProvider : ICheckoutQuoteProvider, IDisposable
{
    private readonly IOptionsMonitor<OrderCatalogClientOptions> optionsMonitor;
    private readonly IOrderCatalogTokenProvider? tokenProvider;
    private readonly Lazy<GrpcChannel> channelLazy;
    private readonly bool ownsChannel;

    /// <summary>
    /// Создаёт gRPC-клиент котировок на базе <see cref="OrderCatalogClientOptions.GrpcAddress"/>.
    /// </summary>
    /// <param name="optionsMonitor">Динамические параметры клиента Catalog.</param>
    /// <param name="tokenProvider">Опциональный поставщик делегированного токена (<c>checkout-quote</c>).</param>
    public GrpcCheckoutQuoteProvider(
        IOptionsMonitor<OrderCatalogClientOptions> optionsMonitor,
        IOrderCatalogTokenProvider? tokenProvider = null)
    {
        this.optionsMonitor = optionsMonitor ?? throw new ArgumentNullException(nameof(optionsMonitor));
        this.tokenProvider = tokenProvider;
        this.ownsChannel = true;
        this.channelLazy = new Lazy<GrpcChannel>(CreateChannel, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>
    /// Создаёт gRPC-клиент поверх переданного канала (удобно для интеграционных и модульных тестов).
    /// </summary>
    /// <param name="channel">Готовый HTTP/2 gRPC-канал.</param>
    /// <param name="optionsMonitor">Параметры таймаутов.</param>
    /// <param name="tokenProvider">Опциональный поставщик делегированного токена.</param>
    internal GrpcCheckoutQuoteProvider(
        GrpcChannel channel,
        IOptionsMonitor<OrderCatalogClientOptions> optionsMonitor,
        IOrderCatalogTokenProvider? tokenProvider = null)
    {
        ArgumentNullException.ThrowIfNull(channel);
        this.optionsMonitor = optionsMonitor ?? throw new ArgumentNullException(nameof(optionsMonitor));
        this.tokenProvider = tokenProvider;
        this.ownsChannel = false;
        this.channelLazy = new Lazy<GrpcChannel>(() => channel, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <inheritdoc />
    public async Task<Result<long, DomainError>> GetUnitPriceKopecksAsync(
        Guid productId,
        int quantity,
        string bearerToken,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (productId == Guid.Empty || quantity <= 0 || !HttpCheckoutQuoteProvider.IsValidToken(bearerToken))
        {
            return Result.Failure<long, DomainError>(CheckoutErrors.CatalogUnavailable());
        }

        var effectiveToken = bearerToken;
        if (this.tokenProvider is not null)
        {
            var tokenResult = await this.tokenProvider.ResolveCatalogTokenAsync(bearerToken, cancellationToken);
            if (tokenResult.IsFailure)
            {
                return Result.Failure<long, DomainError>(tokenResult.Error);
            }

            effectiveToken = tokenResult.Value;
        }

        try
        {
            var client = new CatalogQuoteService.CatalogQuoteServiceClient(this.channelLazy.Value);
            var headers = new Metadata { { "authorization", $"Bearer {effectiveToken}" } };
            var deadline = DateTime.UtcNow.AddSeconds(this.optionsMonitor.CurrentValue.TimeoutSeconds);
            var reply = await client.GetCheckoutQuoteAsync(
                new GetCheckoutQuoteRequest
                {
                    ProductId = productId.ToString("D"),
                    Quantity = quantity
                },
                headers,
                deadline,
                cancellationToken);

            if (!Guid.TryParse(reply.ProductId, out var responseProductId)
                || responseProductId != productId
                || reply.Quantity != quantity
                || reply.UnitPriceKopecks < 0)
            {
                return Result.Failure<long, DomainError>(CheckoutErrors.CatalogUnavailable());
            }

            return Result.Success<long, DomainError>(reply.UnitPriceKopecks);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (RpcException exception) when (exception.StatusCode == StatusCode.Cancelled
                                             && cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        catch (Exception exception) when (exception is RpcException or HttpRequestException or IOException
                                              or OperationCanceledException)
        {
            return Result.Failure<long, DomainError>(CheckoutErrors.CatalogUnavailable());
        }
    }

    /// <inheritdoc />
    public async Task<Result<IReadOnlyDictionary<Guid, long>, DomainError>> GetUnitPricesKopecksAsync(
        IReadOnlyList<CheckoutQuoteItem> items,
        string bearerToken,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        cancellationToken.ThrowIfCancellationRequested();

        if (items.Count == 0)
        {
            return Result.Success<IReadOnlyDictionary<Guid, long>, DomainError>(new Dictionary<Guid, long>(0));
        }

        if (!HttpCheckoutQuoteProvider.IsValidToken(bearerToken))
        {
            return Result.Failure<IReadOnlyDictionary<Guid, long>, DomainError>(CheckoutErrors.CatalogUnavailable());
        }

        var expectedByProduct = new Dictionary<Guid, int>(items.Count);
        var request = new GetCheckoutQuotesBatchRequest();
        foreach (var item in items)
        {
            if (item.ProductId == Guid.Empty || item.Quantity <= 0 || !expectedByProduct.TryAdd(item.ProductId, item.Quantity))
            {
                return Result.Failure<IReadOnlyDictionary<Guid, long>, DomainError>(CheckoutErrors.CatalogUnavailable());
            }

            request.Items.Add(new GetCheckoutQuoteRequest
            {
                ProductId = item.ProductId.ToString("D"),
                Quantity = item.Quantity
            });
        }

        var effectiveToken = bearerToken;
        if (this.tokenProvider is not null)
        {
            var tokenResult = await this.tokenProvider.ResolveCatalogTokenAsync(bearerToken, cancellationToken);
            if (tokenResult.IsFailure)
            {
                return Result.Failure<IReadOnlyDictionary<Guid, long>, DomainError>(tokenResult.Error);
            }

            effectiveToken = tokenResult.Value;
        }

        try
        {
            var client = new CatalogQuoteService.CatalogQuoteServiceClient(this.channelLazy.Value);
            var headers = new Metadata { { "authorization", $"Bearer {effectiveToken}" } };
            var deadline = DateTime.UtcNow.AddSeconds(this.optionsMonitor.CurrentValue.TimeoutSeconds);
            var reply = await client.GetCheckoutQuotesBatchAsync(request, headers, deadline, cancellationToken);

            if (reply.Quotes.Count != items.Count)
            {
                return Result.Failure<IReadOnlyDictionary<Guid, long>, DomainError>(CheckoutErrors.CatalogUnavailable());
            }

            var prices = new Dictionary<Guid, long>(reply.Quotes.Count);
            foreach (var quote in reply.Quotes)
            {
                if (!Guid.TryParse(quote.ProductId, out var responseProductId)
                    || !expectedByProduct.TryGetValue(responseProductId, out var expectedQuantity)
                    || quote.Quantity != expectedQuantity
                    || quote.UnitPriceKopecks < 0
                    || !prices.TryAdd(responseProductId, quote.UnitPriceKopecks))
                {
                    return Result.Failure<IReadOnlyDictionary<Guid, long>, DomainError>(
                        CheckoutErrors.CatalogUnavailable());
                }
            }

            return Result.Success<IReadOnlyDictionary<Guid, long>, DomainError>(prices);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (RpcException exception) when (exception.StatusCode == StatusCode.Cancelled
                                             && cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        catch (Exception exception) when (exception is RpcException or HttpRequestException or IOException
                                              or OperationCanceledException)
        {
            return Result.Failure<IReadOnlyDictionary<Guid, long>, DomainError>(CheckoutErrors.CatalogUnavailable());
        }
    }

    private GrpcChannel CreateChannel()
    {
        var options = this.optionsMonitor.CurrentValue;
        var grpcAddress = options.GrpcAddress
                          ?? throw new InvalidOperationException("OrderCatalogClient:GrpcAddress is not configured.");

        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromSeconds(options.PooledConnectionLifetimeSeconds),
            EnableMultipleHttp2Connections = true,
            AllowAutoRedirect = false,
            UseCookies = false
        };

        return GrpcChannel.ForAddress(
            grpcAddress,
            new GrpcChannelOptions
            {
                HttpHandler = handler,
                DisposeHttpClient = true
            });
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (this.ownsChannel && this.channelLazy.IsValueCreated)
        {
            this.channelLazy.Value.Dispose();
        }
    }
}
