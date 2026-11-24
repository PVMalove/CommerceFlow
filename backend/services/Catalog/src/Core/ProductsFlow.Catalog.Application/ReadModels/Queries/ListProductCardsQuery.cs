using ProductsFlow.Kernel.Platform.Cqrs;
using ProductsFlow.Kernel.Platform.Pagination;

namespace ProductsFlow.Catalog.Application.ReadModels.Queries;

/// <summary>
/// Запрос сборной витрины товаров (с остатками из <c>Inventory</c>, популярностью из <c>Order</c> и владельцами из <c>Identity</c>)
/// из выделенной PostgreSQL Read-Model БД.
/// </summary>
/// <param name="Limit">Размер страницы от 1 до 100.</param>
/// <param name="Category">Фильтр по категории либо <c>null</c>.</param>
/// <param name="MinPrice">Минимальная цена в рублях либо <c>null</c>.</param>
/// <param name="MaxPrice">Максимальная цена в рублях либо <c>null</c>.</param>
/// <param name="OnlyInStock">При <c>true</c> возвращает только товары в наличии на складе.</param>
/// <param name="Sort">Порядок сортировки (включая <see cref="CatalogProductCardSortOption.Popular"/>).</param>
/// <param name="AfterCursor">Непрозрачный курсор следующей страницы либо <c>null</c>.</param>
public sealed record ListProductCardsQuery(
    int Limit = 20,
    string? Category = null,
    decimal? MinPrice = null,
    decimal? MaxPrice = null,
    bool OnlyInStock = false,
    CatalogProductCardSortOption Sort = CatalogProductCardSortOption.Newest,
    string? AfterCursor = null) : IQuery<Page<CatalogProductCardView>>;
