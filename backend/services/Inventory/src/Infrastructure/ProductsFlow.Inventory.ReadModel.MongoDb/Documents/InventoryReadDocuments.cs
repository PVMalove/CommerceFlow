namespace ProductsFlow.Inventory.ReadModel.MongoDb.Documents;

/// <summary>
/// Денормализованный документ остатка товара в MongoDB Read-Model БД (<c>inventory_stock_views</c>).
/// </summary>
/// <param name="ProductId">Идентификатор товара (ключ документа).</param>
/// <param name="Quantity">Общее количество на складе.</param>
/// <param name="Reserved">Зарезервированное количество.</param>
/// <param name="Available">Доступное к резервированию количество (<c>Quantity - Reserved</c>).</param>
/// <param name="ProjectionVersion">Монотонная версия проекции для защиты от out-of-order доставки событий.</param>
/// <param name="UpdatedAtUtc">Метка последнего обновления проекции в UTC.</param>
public sealed record InventoryStockDocument(
    Guid ProductId,
    int Quantity,
    int Reserved,
    int Available,
    long ProjectionVersion,
    DateTimeOffset UpdatedAtUtc);

/// <summary>
/// Встроенная строка товара в документе карточки резерва MongoDB.
/// </summary>
/// <param name="ProductId">Идентификатор товара.</param>
/// <param name="RequestedQuantity">Запрошенное количество.</param>
/// <param name="Status">Статус позиции (<c>confirmed</c> или <c>unavailable</c>).</param>
public sealed record InventoryReservationLineDocument(
    Guid ProductId,
    int RequestedQuantity,
    string Status);

/// <summary>
/// Денормализованный документ карточки резерва заказа в MongoDB Read-Model БД (<c>inventory_reservation_views</c>).
/// </summary>
/// <param name="OrderId">Идентификатор заказа (ключ документа).</param>
/// <param name="Status">Текущий статус резерва (<c>active</c>, <c>allocated</c>, <c>released</c>, <c>expired</c>).</param>
/// <param name="ExpiresAtUtc">Срок действия резерва в UTC.</param>
/// <param name="Lines">Встроенный массив строк резерва без реляционных <c>JOIN</c>.</param>
/// <param name="ProjectionVersion">Монотонная версия проекции.</param>
/// <param name="UpdatedAtUtc">Метка последнего обновления в UTC.</param>
public sealed record InventoryReservationDocument(
    Guid OrderId,
    string Status,
    DateTimeOffset ExpiresAtUtc,
    IReadOnlyList<InventoryReservationLineDocument> Lines,
    long ProjectionVersion,
    DateTimeOffset UpdatedAtUtc);
