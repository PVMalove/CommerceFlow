using ProductsFlow.Catalog.Contracts.Grpc;

namespace ProductsFlow.Storefront.Application.Abstractions;

/// <summary>
/// Клиентский порт к внутреннему gRPC-сервису <c>CatalogReadService</c>.
/// </summary>
public interface IBffCatalogClient
{
    /// <summary>Запрашивает страницу карточек товаров витрины.</summary>
    Task<ListProductCardsResponse> ListProductCardsAsync(
        ListProductCardsRequest request,
        string tenantId,
        CancellationToken cancellationToken);

    /// <summary>Запрашивает детальную карточку товара по идентификатору.</summary>
    Task<ProductCard> GetProductCardAsync(
        GetProductCardRequest request,
        string tenantId,
        CancellationToken cancellationToken);

    /// <summary>Выполняет поиск товаров через проекцию Catalog.</summary>
    Task<SearchProductsResponse> SearchProductsAsync(
        SearchProductsRequest request,
        string tenantId,
        CancellationToken cancellationToken);

    /// <summary>Пакетно запрашивает краткие данные товаров для обогащения корзины.</summary>
    Task<BatchGetCartProductsResponse> BatchGetCartProductsAsync(
        BatchGetCartProductsRequest request,
        string tenantId,
        CancellationToken cancellationToken);
}
