using ProductsFlow.Catalog.Domain.Aggregates;
using ProductsFlow.Catalog.Domain.Snapshots;

namespace ProductsFlow.Catalog.Application.Products;

/// <summary>
/// Преобразует агрегаты и снимки в ответы без передачи наружу событий и поисковой ревизии.
/// </summary>
public sealed class ProductViewMapper
{
    /// <summary>
    /// Возвращает карточку товара без подписанного URL изображения.
    /// </summary>
    /// <param name="product">Агрегат, прочитанный или изменённый текущим сценарием.</param>
    /// <returns>Независимый от ORM снимок публичных полей.</returns>
    public ProductView Map(Product product)
    {
        return Map(product.Snapshot());
    }

    /// <summary>
    /// Возвращает публичную карточку из неизменяемого снимка витрины без восстановления агрегата.
    /// </summary>
    /// <param name="state">Снимок результатов запроса, не используемый для записи предметных изменений.</param>
    /// <returns>Публичные поля товара без версии потока и внутренних событий.</returns>
    public ProductView Map(ProductState state)
    {
        return new ProductView(
            state.Id.Value,
            state.Name.Value,
            state.Description,
            state.Price.Value,
            state.Category.Value,
            state.OwnerId.Value,
            state.IsActive);
    }
}
