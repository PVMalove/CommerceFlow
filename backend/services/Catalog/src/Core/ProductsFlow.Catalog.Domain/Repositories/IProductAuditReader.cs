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

    /// <summary>Проверяет, остался ли аудит у удалённого товара.</summary>
    /// <param name="productId">Идентификатор товара.</param>
    /// <param name="cancellationToken">Токен отмены чтения.</param>
    /// <returns>Признак наличия записей.</returns>
    async Task<bool> ExistsAsync(Guid productId, CancellationToken cancellationToken = default) =>
        (await GetByProductAsync(productId, cancellationToken)).Count > 0;

    /// <summary>Читает ограниченную страницу журнала после указанной записи.</summary>
    /// <param name="productId">Идентификатор товара.</param>
    /// <param name="limit">Максимальное число записей.</param>
    /// <param name="beforeId">Идентификатор последней записи предыдущей страницы.</param>
    /// <param name="cancellationToken">Токен отмены чтения.</param>
    /// <returns>Страница в порядке убывания времени и идентификатора.</returns>
    async Task<IReadOnlyList<ProductAuditEntry>> GetPageAsync(Guid productId, int limit, long? beforeId,
        CancellationToken cancellationToken = default)
    {
        var entries = await GetByProductAsync(productId, cancellationToken);
        return (beforeId is null
            ? entries
            : entries.SkipWhile(entry => entry.Id != beforeId.Value).Skip(1)).Take(limit).ToArray();
    }
}
