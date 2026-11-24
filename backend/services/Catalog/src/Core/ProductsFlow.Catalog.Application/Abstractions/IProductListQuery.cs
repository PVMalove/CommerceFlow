using ProductsFlow.Catalog.Domain.Specifications;

namespace ProductsFlow.Catalog.Application.Abstractions;

/// <summary>
/// Чтение публичной витрины с курсорной навигацией.
/// </summary>
public interface IProductListQuery
{
    /// <summary>
    /// Возвращает видимые товары с активными известными владельцами.
    /// </summary>
    /// <param name="limit">Размер страницы от <c>1</c> до <see cref="int.MaxValue"/> минус один.</param>
    /// <param name="after">Курсор следующей страницы либо <c>null</c>.</param>
    /// <param name="before">Курсор предыдущей страницы либо <c>null</c>; несовместим с <paramref name="after"/>.</param>
    /// <param name="category">Категория либо <c>null</c> для всех категорий.</param>
    /// <param name="minPrice">Минимальная цена в рублях либо <c>null</c>.</param>
    /// <param name="maxPrice">Максимальная цена в рублях либо <c>null</c>.</param>
    /// <param name="sort">Порядок витрины.</param>
    /// <param name="cancellationToken">Токен отмены чтения.</param>
    /// <returns>Страница с курсорами; пустая коллекция без курсоров при отсутствии совпадений.</returns>
    Task<ProductPage> ExecuteAsync(
        int limit,
        CatalogListCursor? after,
        CatalogListCursor? before,
        string? category,
        decimal? minPrice,
        decimal? maxPrice,
        ProductListSortOption sort,
        CancellationToken cancellationToken = default);
}
