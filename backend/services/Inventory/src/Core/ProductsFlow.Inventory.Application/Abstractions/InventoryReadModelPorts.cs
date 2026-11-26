namespace ProductsFlow.Inventory.Application.Abstractions;

/// <summary>
/// Проекция складского остатка товара для сценариев чтения (MongoDB Read-Model БД).
/// </summary>
/// <param name="ProductId">Идентификатор товара.</param>
/// <param name="Quantity">Общий остаток на складе.</param>
/// <param name="Reserved">Зарезервированное количество.</param>
/// <param name="Available">Доступное для резервирования количество.</param>
/// <param name="ProjectionVersion">Монотонная версия проекции.</param>
/// <param name="UpdatedAtUtc">Метка последнего обновления проекции в UTC.</param>
public sealed record InventoryStockReadView(
    Guid ProductId,
    int Quantity,
    int Reserved,
    int Available,
    long ProjectionVersion,
    DateTimeOffset UpdatedAtUtc);

/// <summary>
/// Проекция строки резерва в карточке заказа (MongoDB Read-Model БД).
/// </summary>
/// <param name="ProductId">Идентификатор товара.</param>
/// <param name="RequestedQuantity">Запрошенное количество.</param>
/// <param name="Status">Статус строки (<c>confirmed</c> или <c>unavailable</c>).</param>
public sealed record InventoryReservationLineReadView(
    Guid ProductId,
    int RequestedQuantity,
    string Status);

/// <summary>
/// Проекция карточки резерва заказа со встроенными строками (MongoDB Read-Model БД).
/// </summary>
/// <param name="OrderId">Идентификатор заказа.</param>
/// <param name="Status">Текущий статус резерва.</param>
/// <param name="ExpiresAtUtc">Срок действия резерва в UTC.</param>
/// <param name="Lines">Встроенные строки резерва.</param>
/// <param name="ProjectionVersion">Монотонная версия проекции.</param>
/// <param name="UpdatedAtUtc">Метка последнего обновления в UTC.</param>
public sealed record InventoryReservationReadView(
    Guid OrderId,
    string Status,
    DateTimeOffset ExpiresAtUtc,
    IReadOnlyList<InventoryReservationLineReadView> Lines,
    long ProjectionVersion,
    DateTimeOffset UpdatedAtUtc);

/// <summary>
/// Узкий ISP-порт чтения проекций Inventory из документной Read-Model БД (MongoDB) для <c>Host.Api</c>.
/// </summary>
public interface IInventoryReadModelReader
{
    /// <summary>
    /// Возвращает проекцию складского остатка товара по идентификатору.
    /// </summary>
    /// <param name="productId">Идентификатор товара.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Проекция остатка либо <c>null</c>, если товар не найден.</returns>
    Task<InventoryStockReadView?> GetStockByProductIdAsync(Guid productId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Возвращает проекцию карточки резерва по идентификатору заказа.
    /// </summary>
    /// <param name="orderId">Идентификатор заказа.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Проекция резерва либо <c>null</c>, если резерв не найден.</returns>
    Task<InventoryReservationReadView?> GetReservationByOrderIdAsync(Guid orderId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Узкий ISP-порт идемпотентного обновления проекций Inventory в MongoDB для <c>Host.ReadModelWorker</c>.
/// </summary>
public interface IInventoryReadModelProjector
{
    /// <summary>
    /// Идемпотентно обновляет проекцию складского остатка (только при большей версии проекции).
    /// </summary>
    /// <param name="view">Актуальное состояние проекции остатка.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    Task UpsertStockAsync(InventoryStockReadView view, CancellationToken cancellationToken = default);

    /// <summary>
    /// Идемпотентно обновляет проекцию карточки резерва заказа.
    /// </summary>
    /// <param name="view">Актуальное состояние проекции резерва.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    Task UpsertReservationAsync(InventoryReservationReadView view, CancellationToken cancellationToken = default);
}
