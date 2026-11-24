using ProductsFlow.Catalog.Domain.Entities;
using ProductsFlow.Catalog.Domain.ValueObjects;

namespace ProductsFlow.Catalog.Domain.Repositories;

/// <summary>
/// Узкий интерфейс чтения метаданных изображений (ISP: отделён от записи агрегата для запросов витрины и поиска).
/// </summary>
public interface IProductImageReader
{
    /// <summary>
    /// Возвращает метаданные изображения товара.
    /// </summary>
    /// <param name="productId">Идентификатор товара.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Сущность метаданных либо <c>null</c>, если изображение отсутствует.</returns>
    Task<ProductImage?> GetProductImageAsync(ProductId productId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Возвращает метаданные изображений для пакета товаров за один запрос (устраняет проблему N+1).
    /// </summary>
    /// <param name="productIds">Идентификаторы товаров для пакетного чтения.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Словарь метаданных изображений по идентификатору товара.</returns>
    Task<IReadOnlyDictionary<ProductId, ProductImage>> GetProductImagesByIdsAsync(
        IReadOnlyList<ProductId> productIds,
        CancellationToken cancellationToken = default);
}
