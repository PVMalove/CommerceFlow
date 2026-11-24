using ProductsFlow.Catalog.Application.Products;
using ProductsFlow.Catalog.Application.Search;
using ProductsFlow.Kernel.Platform.Pagination;

namespace ProductsFlow.Catalog.Application.Abstractions;

/// <summary>
/// Интерфейс чтения публичного поискового индекса товаров (OpenSearch + Redis-декоратор через Scrutor).
/// </summary>
public interface IProductSearchReader
{
    /// <summary>
    /// Выполняет полнотекстовый и фасетный поиск активных товаров с активными владельцами.
    /// </summary>
    /// <param name="criteria">Проверенные параметры поиска, фильтры, сортировка и курсор <c>search_after</c>.</param>
    /// <param name="cancellationToken">Токен отмены поискового запроса.</param>
    /// <returns>Страница карточек товара (без подписанных URL изображений) и курсор следующей страницы.</returns>
    Task<Page<ProductView>> SearchAsync(
        ProductSearchCriteria criteria,
        CancellationToken cancellationToken = default);
}
