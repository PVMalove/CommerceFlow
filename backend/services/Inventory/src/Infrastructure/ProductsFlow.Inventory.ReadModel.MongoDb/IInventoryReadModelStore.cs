using ProductsFlow.Inventory.ReadModel.MongoDb.Documents;

namespace ProductsFlow.Inventory.ReadModel.MongoDb;

/// <summary>
/// Контракт чтения и идемпотентного обновления документных проекций Inventory в MongoDB.
/// </summary>
public interface IInventoryReadModelStore
{
    /// <summary>
    /// Возвращает проекцию складского остатка по идентификатору товара.
    /// </summary>
    /// <param name="productId">Идентификатор товара.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Документ остатка либо <c>null</c>.</returns>
    Task<InventoryStockDocument?> GetStockByProductIdAsync(Guid productId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Возвращает проекцию карточки резерва по идентификатору заказа.
    /// </summary>
    /// <param name="orderId">Идентификатор заказа.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Документ резерва либо <c>null</c>.</returns>
    Task<InventoryReservationDocument?> GetReservationByOrderIdAsync(Guid orderId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Идемпотентно сохраняет проекцию остатка (с проверкой версии проекции).
    /// </summary>
    /// <param name="document">Документ остатка.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    Task UpsertStockAsync(InventoryStockDocument document, CancellationToken cancellationToken = default);

    /// <summary>
    /// Идемпотентно сохраняет проекцию карточки резерва (с проверкой версии проекции).
    /// </summary>
    /// <param name="document">Документ резерва.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    Task UpsertReservationAsync(InventoryReservationDocument document, CancellationToken cancellationToken = default);
}

/// <summary>
/// Заглушка Шага 0 до подключения реального драйвера <c>MongoDB.Driver</c> на Шаге 4.
/// Позволяет собирать DI-графы и проверять <c>ValidateOnBuild = true</c> без запущенного кластера MongoDB.
/// </summary>
public sealed class NullInventoryReadModelStore : IInventoryReadModelStore
{
    /// <inheritdoc />
    public Task<InventoryStockDocument?> GetStockByProductIdAsync(Guid productId, CancellationToken cancellationToken = default) =>
        Task.FromResult<InventoryStockDocument?>(null);

    /// <inheritdoc />
    public Task<InventoryReservationDocument?> GetReservationByOrderIdAsync(Guid orderId, CancellationToken cancellationToken = default) =>
        Task.FromResult<InventoryReservationDocument?>(null);

    /// <inheritdoc />
    public Task UpsertStockAsync(InventoryStockDocument document, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    /// <inheritdoc />
    public Task UpsertReservationAsync(InventoryReservationDocument document, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}
