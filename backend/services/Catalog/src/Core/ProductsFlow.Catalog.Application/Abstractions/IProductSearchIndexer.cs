using ProductsFlow.Catalog.Application.Search;

namespace ProductsFlow.Catalog.Application.Abstractions;

/// <summary>
/// Интерфейс записи документов и флагов видимости в поисковый индекс OpenSearch.
/// </summary>
public interface IProductSearchIndexer
{
    /// <summary>
    /// Индексирует или обновляет документ товара с проверкой <c>SearchRevision</c>.
    /// </summary>
    /// <param name="snapshot">Снимок товара из события каталога.</param>
    /// <param name="ownerIsActive">Актуальный признак активности владельца в поисковом воркере.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Задача, завершающаяся после обновления индекса.</returns>
    Task IndexAsync(
        ProductSearchSnapshot snapshot,
        bool ownerIsActive,
        CancellationToken cancellationToken = default);

    /// <summary>Записывает независимые ревизии товара и состояния владельца.</summary>
    /// <param name="snapshot">Снимок товара.</param>
    /// <param name="ownerIsActive">Признак активности владельца.</param>
    /// <param name="ownerVersion">Версия события Identity.</param>
    /// <param name="cancellationToken">Токен отмены запроса.</param>
    /// <returns>Задача обновления индекса.</returns>
    Task IndexAsync(ProductSearchSnapshot snapshot, bool ownerIsActive, long ownerVersion,
        CancellationToken cancellationToken = default) => IndexAsync(snapshot, ownerIsActive, cancellationToken);

    /// <summary>
    /// Удаляет документ товара по tombstone-событию с проверкой <c>SearchRevision</c>.
    /// </summary>
    /// <param name="tombstone">Минимальный набор полей для безопасного удаления из индекса.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Задача, завершающаяся после удаления документа.</returns>
    Task DeleteAsync(
        ProductSearchTombstone tombstone,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Обновляет флаг активности владельца во всех проиндексированных документах этого владельца.
    /// </summary>
    /// <param name="userId">Идентификатор владельца.</param>
    /// <param name="isActive">Новое состояние активности владельца.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Задача, завершающаяся после массового обновления документов.</returns>
    Task SetOwnerActiveAsync(
        Guid userId,
        bool isActive,
        CancellationToken cancellationToken = default);

    /// <summary>Применяет состояние владельца с защитой от устаревших событий.</summary>
    /// <param name="userId">Идентификатор владельца.</param>
    /// <param name="isActive">Признак активности.</param>
    /// <param name="ownerVersion">Версия события Identity.</param>
    /// <param name="cancellationToken">Токен отмены запроса.</param>
    /// <returns>Задача обновления индекса.</returns>
    Task SetOwnerActiveAsync(Guid userId, bool isActive, long ownerVersion,
        CancellationToken cancellationToken = default) =>
        SetOwnerActiveAsync(userId, isActive, cancellationToken);
}
