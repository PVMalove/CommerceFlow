using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using ProductsFlow.Catalog.Api.Authentication;
using ProductsFlow.Catalog.Application.Products;
using ProductsFlow.Catalog.Application.Products.Queries;
using ProductsFlow.Catalog.Contracts.Grpc;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;

namespace ProductsFlow.Catalog.Api.Grpc;

/// <summary>
/// Серверная реализация gRPC-контракта <see cref="CatalogQuoteService"/> (порт <c>8081</c>, HTTP/2 h2c)
/// для выдачи авторитетных котировок товаров микросервису <c>Order</c>.
/// Работает поверх общего ASP.NET Core конвейера аутентификации (<c>Bearer JWT</c>) и декорированного CQRS-обработчика.
/// </summary>
[Authorize]
public sealed class CatalogQuoteGrpcService(
    IQueryHandler<GetCheckoutQuoteQuery, CheckoutQuoteView> handler,
    IQueryHandler<GetCheckoutQuotesBatchQuery, IReadOnlyList<CheckoutQuoteView>> batchHandler,
    CatalogActorAccessor actors) : CatalogQuoteService.CatalogQuoteServiceBase
{
    /// <inheritdoc />
    public override async Task<GetCheckoutQuoteReply> GetCheckoutQuote(
        GetCheckoutQuoteRequest request,
        ServerCallContext context)
    {
        if (!Guid.TryParse(request.ProductId, out var productId) || productId == Guid.Empty)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "invalid_product_id"));
        }

        var actor = actors.Required(context.GetHttpContext());
        var result = await handler.Handle(
            new GetCheckoutQuoteQuery(productId, request.Quantity, actor),
            context.CancellationToken);

        if (result.IsFailure)
        {
            throw ToRpcException(result.Error);
        }

        var quote = result.Value;
        return new GetCheckoutQuoteReply
        {
            ProductId = quote.ProductId.ToString("D"),
            Description = quote.Description,
            UnitPriceKopecks = quote.UnitPriceKopecks,
            Quantity = quote.Quantity,
            DiscountAmount = quote.DiscountAmount
        };
    }

    /// <inheritdoc />
    public override async Task<GetCheckoutQuotesBatchReply> GetCheckoutQuotesBatch(
        GetCheckoutQuotesBatchRequest request,
        ServerCallContext context)
    {
        if (request.Items.Count is 0 or > 100)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "invalid_batch_size"));
        }

        var actor = actors.Required(context.GetHttpContext());
        var seenProducts = new HashSet<Guid>(request.Items.Count);
        var items = new List<CheckoutQuoteBatchItem>(request.Items.Count);

        foreach (var item in request.Items)
        {
            if (!Guid.TryParse(item.ProductId, out var productId)
                || productId == Guid.Empty
                || !seenProducts.Add(productId))
            {
                throw new RpcException(new Status(StatusCode.InvalidArgument, "invalid_product_id"));
            }

            items.Add(new CheckoutQuoteBatchItem(productId, item.Quantity));
        }

        var result = await batchHandler.Handle(
            new GetCheckoutQuotesBatchQuery(items, actor),
            context.CancellationToken);

        if (result.IsFailure)
        {
            throw ToRpcException(result.Error);
        }

        var reply = new GetCheckoutQuotesBatchReply();
        foreach (var quote in result.Value)
        {
            reply.Quotes.Add(new GetCheckoutQuoteReply
            {
                ProductId = quote.ProductId.ToString("D"),
                Description = quote.Description,
                UnitPriceKopecks = quote.UnitPriceKopecks,
                Quantity = quote.Quantity,
                DiscountAmount = quote.DiscountAmount
            });
        }

        return reply;
    }

    internal static RpcException ToRpcException(DomainError error)
    {
        if (string.Equals(error.Code, "IDENTITY_UNAVAILABLE", StringComparison.Ordinal))
        {
            return new RpcException(new Status(StatusCode.Unavailable, error.Code));
        }

        var statusCode = error.Type switch
        {
            ErrorType.Validation => StatusCode.InvalidArgument,
            ErrorType.NotFound => StatusCode.NotFound,
            ErrorType.Conflict => StatusCode.FailedPrecondition,
            ErrorType.Forbidden => StatusCode.PermissionDenied,
            ErrorType.Unauthorized => StatusCode.Unauthenticated,
            _ => StatusCode.Internal
        };

        return new RpcException(new Status(statusCode, error.Code));
    }
}
