using Grpc.Core;
using ProductsFlow.Catalog.Application.Pagination;
using ProductsFlow.Catalog.Application.Products;
using ProductsFlow.Catalog.Application.ReadModels;
using ProductsFlow.Catalog.Application.ReadModels.Queries;
using ProductsFlow.Catalog.Application.Search.Queries;
using ProductsFlow.Catalog.Contracts.Grpc;
using ProductsFlow.Contracts.Grpc;
using ProductsFlow.Contracts.Grpc.Common;
using ProductsFlow.Kernel.Domain.Errors;
using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Pagination;

namespace ProductsFlow.Catalog.Api.Grpc;

/// <summary>
/// Серверная реализация gRPC-контракта <see cref="CatalogReadService"/> (порт <c>8081</c>, HTTP/2 h2c)
/// для BFF: публичное чтение витрины, карточки товара, полнотекстового поиска и пакетного обогащения корзины.
/// </summary>
public sealed class CatalogReadGrpcService(
    IQueryHandler<ListProductCardsQuery, Page<CatalogProductCardView>> listCardsHandler,
    IQueryHandler<GetProductCardQuery, CatalogProductCardView> getCardHandler,
    IQueryHandler<SearchProductsQuery, Page<ProductView>> searchHandler)
    : CatalogReadService.CatalogReadServiceBase
{
    private const string ErrorDomain = "productsflow.catalog.v1";
    private const string CurrencyRub = "RUB";
    private const int DefaultLimit = 20;
    private const int MaxLimit = 50;
    private const int MaxBatchIds = 100;
    private const long MaxMoneyMinor = 9_007_199_254_740_991L;

    /// <inheritdoc />
    public override async Task<ListProductCardsResponse> ListProductCards(
        ListProductCardsRequest request,
        ServerCallContext context)
    {
        var limit = ValidateLimit(request.HasLimit ? request.Limit : null);
        ValidatePriceRange(
            request.HasMinPriceMinor ? request.MinPriceMinor : null,
            request.HasMaxPriceMinor ? request.MaxPriceMinor : null);

        var sort = request.Sort switch
        {
            CatalogSort.Unspecified or CatalogSort.Newest => CatalogProductCardSortOption.Newest,
            CatalogSort.PriceAsc => CatalogProductCardSortOption.PriceAsc,
            CatalogSort.PriceDesc => CatalogProductCardSortOption.PriceDesc,
            CatalogSort.Popular => CatalogProductCardSortOption.Popular,
            _ => throw InvalidArgument("INVALID_REQUEST", "Некорректный порядок сортировки витрины.", "sort")
        };

        var query = new ListProductCardsQuery(
            Limit: limit,
            Category: request.HasCategory ? request.Category : null,
            MinPrice: request.HasMinPriceMinor ? MinorToRubles(request.MinPriceMinor) : null,
            MaxPrice: request.HasMaxPriceMinor ? MinorToRubles(request.MaxPriceMinor) : null,
            OnlyInStock: request.OnlyInStock,
            Sort: sort,
            AfterCursor: request.HasAfter ? request.After : null);

        var result = await listCardsHandler.Handle(query, context.CancellationToken);
        if (result.IsFailure)
        {
            throw ToRpcException(result.Error);
        }

        var response = new ListProductCardsResponse();
        foreach (var card in result.Value.Items)
        {
            response.Items.Add(ToCatalogItem(card));
        }

        if (!string.IsNullOrEmpty(result.Value.PageInfo.NextCursor))
        {
            response.NextCursor = result.Value.PageInfo.NextCursor;
        }

        return response;
    }

    /// <inheritdoc />
    public override async Task<ProductCard> GetProductCard(
        GetProductCardRequest request,
        ServerCallContext context)
    {
        if (!Guid.TryParse(request.ProductId, out var productId) || productId == Guid.Empty)
        {
            throw InvalidArgument("INVALID_REQUEST", "Некорректный идентификатор товара.", "product_id");
        }

        var result = await getCardHandler.Handle(
            new GetProductCardQuery(productId, Actor: null),
            context.CancellationToken);
        if (result.IsFailure)
        {
            throw ToRpcException(result.Error);
        }

        var card = result.Value;
        return new ProductCard
        {
            Item = ToCatalogItem(card),
            Description = card.Description
        };
    }

    /// <inheritdoc />
    public override async Task<SearchProductsResponse> SearchProducts(
        SearchProductsRequest request,
        ServerCallContext context)
    {
        var trimmedQuery = (request.Query ?? string.Empty).Trim();
        if (trimmedQuery.Length is 0 or > 128)
        {
            throw InvalidArgument("INVALID_REQUEST", "Поисковый запрос должен содержать от 1 до 128 символов.", "q");
        }

        var limit = ValidateLimit(request.HasLimit ? request.Limit : null);
        ValidatePriceRange(
            request.HasMinPriceMinor ? request.MinPriceMinor : null,
            request.HasMaxPriceMinor ? request.MaxPriceMinor : null);

        var sort = request.Sort switch
        {
            SearchSort.Unspecified or SearchSort.Relevance => SearchSortOption.Relevance,
            SearchSort.Newest => SearchSortOption.Newest,
            SearchSort.PriceAsc => SearchSortOption.PriceAsc,
            SearchSort.PriceDesc => SearchSortOption.PriceDesc,
            _ => throw InvalidArgument("INVALID_REQUEST", "Некорректный порядок сортировки поиска.", "sort")
        };

        var query = new SearchProductsQuery(
            Query: trimmedQuery,
            Category: request.HasCategory ? request.Category : null,
            MinPrice: request.HasMinPriceMinor ? MinorToRubles(request.MinPriceMinor) : null,
            MaxPrice: request.HasMaxPriceMinor ? MinorToRubles(request.MaxPriceMinor) : null,
            Sort: sort,
            Limit: limit,
            Cursor: request.HasAfter ? request.After : null);

        var result = await searchHandler.Handle(query, context.CancellationToken);
        if (result.IsFailure)
        {
            throw ToRpcException(result.Error);
        }

        var response = new SearchProductsResponse();
        foreach (var item in result.Value.Items)
        {
            response.Items.Add(ToProductSummary(item));
        }

        if (!string.IsNullOrEmpty(result.Value.PageInfo.NextCursor))
        {
            response.NextCursor = result.Value.PageInfo.NextCursor;
        }

        return response;
    }

    /// <inheritdoc />
    public override async Task<BatchGetCartProductsResponse> BatchGetCartProducts(
        BatchGetCartProductsRequest request,
        ServerCallContext context)
    {
        if (request.ProductIds.Count is 0 or > MaxBatchIds)
        {
            throw InvalidArgument("INVALID_REQUEST", "Ожидается от 1 до 100 идентификаторов товаров.", "product_ids");
        }

        var seen = new HashSet<Guid>(request.ProductIds.Count);
        var ids = new List<Guid>(request.ProductIds.Count);
        foreach (var rawId in request.ProductIds)
        {
            if (!Guid.TryParse(rawId, out var id) || id == Guid.Empty || !seen.Add(id))
            {
                throw InvalidArgument("INVALID_REQUEST", "Идентификаторы товаров должны быть уникальными UUID.", "product_ids");
            }

            ids.Add(id);
        }

        var response = new BatchGetCartProductsResponse();
        foreach (var productId in ids)
        {
            var result = await getCardHandler.Handle(
                new GetProductCardQuery(productId, Actor: null),
                context.CancellationToken);
            if (result.IsFailure)
            {
                if (result.Error.Type is ErrorType.NotFound or ErrorType.Forbidden)
                {
                    continue;
                }

                throw ToRpcException(result.Error);
            }

            var card = result.Value;
            if (!card.IsActive)
            {
                continue;
            }

            var summary = new CartProductSummary
            {
                ProductId = card.Id.ToString("D"),
                Name = card.Name
            };
            if (!string.IsNullOrEmpty(card.ImageUrl))
            {
                summary.ImageUrl = card.ImageUrl;
            }

            response.Items.Add(summary);
        }

        return response;
    }

    private static CatalogItem ToCatalogItem(CatalogProductCardView card)
    {
        var product = new ProductSummary
        {
            ProductId = card.Id.ToString("D"),
            Name = card.Name,
            Category = card.Category,
            Price = ToMoney(card.Price)
        };
        if (!string.IsNullOrEmpty(card.ImageUrl))
        {
            product.ImageUrl = card.ImageUrl;
        }

        return new CatalogItem
        {
            Product = product,
            InStock = card.IsInStock
        };
    }

    private static ProductSummary ToProductSummary(ProductView view)
    {
        var summary = new ProductSummary
        {
            ProductId = view.Id.ToString("D"),
            Name = view.Name,
            Category = view.Category,
            Price = ToMoney(view.Price)
        };
        if (!string.IsNullOrEmpty(view.ImageUrl))
        {
            summary.ImageUrl = view.ImageUrl;
        }

        return summary;
    }

    private static Money ToMoney(decimal rubles)
    {
        var minor = checked((long)Math.Round(rubles * 100m, 0, MidpointRounding.AwayFromZero));
        return new Money
        {
            AmountMinor = minor,
            Currency = CurrencyRub
        };
    }

    private static decimal MinorToRubles(long minor) => minor / 100m;

    private static int ValidateLimit(uint? rawLimit)
    {
        if (rawLimit is null)
        {
            return DefaultLimit;
        }

        if (rawLimit.Value is 0 or > MaxLimit)
        {
            throw InvalidArgument("INVALID_REQUEST", "Размер страницы должен быть в диапазоне 1–50.", "limit");
        }

        return (int)rawLimit.Value;
    }

    private static void ValidatePriceRange(long? minMinor, long? maxMinor)
    {
        if (minMinor is < 0 or > MaxMoneyMinor)
        {
            throw InvalidArgument("INVALID_REQUEST", "Минимальная цена вне допустимого диапазона.", "min_price_minor");
        }

        if (maxMinor is < 0 or > MaxMoneyMinor)
        {
            throw InvalidArgument("INVALID_REQUEST", "Максимальная цена вне допустимого диапазона.", "max_price_minor");
        }

        if (minMinor.HasValue && maxMinor.HasValue && minMinor.Value > maxMinor.Value)
        {
            throw InvalidArgument("INVALID_REQUEST", "Минимальная цена не может превышать максимальную.", "min_price_minor");
        }
    }

    private static RpcException InvalidArgument(string reason, string message, string? field = null) =>
        GrpcRichStatus.CreateException(
            StatusCode.InvalidArgument,
            message,
            ErrorDomain,
            reason,
            field is null ? null : [new GrpcFieldViolation(field, message, reason)]);

    internal static RpcException ToRpcException(DomainError error)
    {
        var reason = string.IsNullOrWhiteSpace(error.Code)
            ? "CATALOG_ERROR"
            : error.Code.ToUpperInvariant();

        if (reason.Contains("CURSOR", StringComparison.Ordinal))
        {
            return GrpcRichStatus.CreateException(
                StatusCode.InvalidArgument,
                error.Description,
                ErrorDomain,
                "INVALID_CURSOR",
                [new GrpcFieldViolation("after", error.Description, "INVALID_CURSOR")]);
        }

        var statusCode = error.Type switch
        {
            ErrorType.Validation => StatusCode.InvalidArgument,
            ErrorType.NotFound => StatusCode.NotFound,
            ErrorType.Conflict => StatusCode.FailedPrecondition,
            ErrorType.Forbidden => StatusCode.PermissionDenied,
            ErrorType.Unauthorized => StatusCode.Unauthenticated,
            _ => StatusCode.Unavailable
        };

        return GrpcRichStatus.CreateException(statusCode, error.Description, ErrorDomain, reason);
    }
}
