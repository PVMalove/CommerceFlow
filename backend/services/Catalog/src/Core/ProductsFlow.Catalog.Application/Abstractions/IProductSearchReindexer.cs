using ProductsFlow.Catalog.Application.Search;

namespace ProductsFlow.Catalog.Application.Abstractions;

/// <summary>
/// Расширение индексатора для пересборки поискового индекса без простоя (alias swap).
/// </summary>
public interface IProductSearchReindexer : IProductSearchIndexer
{
    /// <summary>
    /// Создаёт новый теневой индекс для полной пересборки.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Задача, завершающаяся после подготовки индекса.</returns>
    Task BeginReindexAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Записывает документ товара в теневой индекс при пересборке.
    /// </summary>
    /// <param name="snapshot">Снимок товара.</param>
    /// <param name="ownerIsActive">Признак активности владельца.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Задача, завершающаяся после записи документа.</returns>
    Task IndexRebuildAsync(
        ProductSearchSnapshot snapshot,
        bool ownerIsActive,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Атомарно переключает алиас чтения на новый индекс и удаляет устаревший.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Задача, завершающаяся после переключения алиаса.</returns>
    Task CompleteReindexAsync(CancellationToken cancellationToken = default);
}
