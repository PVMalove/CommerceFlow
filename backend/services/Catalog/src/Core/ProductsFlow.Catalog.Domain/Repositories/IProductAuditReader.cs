using ProductsFlow.Catalog.Domain.Specifications;

namespace ProductsFlow.Catalog.Domain.Repositories;

/// <summary>
/// Чтение истории товара независимо от его текущего существования.
/// </summary>
public interface IProductAuditReader
{
    /// <summary>
    /// Возвращает историю товара, начиная с последних изменений.
    /// </summary>
    /// <param name="productId">Идентификатор существующего или удалённого товара.</param>
    /// <param name="cancellationToken">Токен отмены чтения.</param>
    /// <returns>История по убыванию времени и номера записи; пустая коллекция при отсутствии истории.</returns>
    Task<IReadOnlyList<ProductAuditEntry>> GetByProductAsync(
        Guid productId,
        CancellationToken cancellationToken = default);
}
