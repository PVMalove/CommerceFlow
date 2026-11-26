using MongoDB.Bson.Serialization.Attributes;

namespace ProductsFlow.Inventory.ReadModel.MongoDb.Documents;

/// <summary>
/// BSON-документ складского остатка товара в коллекции MongoDB <c>inventory_stock_views</c>.
/// Идентификатор хранится как каноническая UUID-строка (<c>D</c>) для кросс-языковой совместимости.
/// </summary>
public sealed class MongoInventoryStockDocument
{
    /// <summary>Идентификатор товара (первичный ключ <c>_id</c>).</summary>
    [BsonId]
    [BsonElement("_id")]
    public string ProductId { get; set; } = string.Empty;

    /// <summary>Общее количество на складе.</summary>
    [BsonElement("quantity")]
    public int Quantity { get; set; }

    /// <summary>Зарезервированное количество.</summary>
    [BsonElement("reserved")]
    public int Reserved { get; set; }

    /// <summary>Доступное к резервированию количество.</summary>
    [BsonElement("available")]
    public int Available { get; set; }

    /// <summary>Монотонная версия проекции (watermark против out-of-order доставки).</summary>
    [BsonElement("projection_version")]
    public long ProjectionVersion { get; set; }

    /// <summary>Метка последнего обновления в UTC.</summary>
    [BsonElement("updated_at_utc")]
    public DateTime UpdatedAtUtc { get; set; }

    /// <summary>Преобразует транспортную модель в BSON-документ.</summary>
    public static MongoInventoryStockDocument From(InventoryStockDocument source) => new()
    {
        ProductId = source.ProductId.ToString("D"),
        Quantity = source.Quantity,
        Reserved = source.Reserved,
        Available = source.Available,
        ProjectionVersion = source.ProjectionVersion,
        UpdatedAtUtc = source.UpdatedAtUtc.UtcDateTime
    };

    /// <summary>Преобразует BSON-документ обратно в транспортную модель.</summary>
    public InventoryStockDocument ToDocument() => new(
        Guid.Parse(ProductId),
        Quantity,
        Reserved,
        Available,
        ProjectionVersion,
        new DateTimeOffset(DateTime.SpecifyKind(UpdatedAtUtc, DateTimeKind.Utc)));
}

/// <summary>
/// Встроенная BSON-строка позиции резерва внутри документа <see cref="MongoInventoryReservationDocument"/>.
/// </summary>
public sealed class MongoInventoryReservationLineDocument
{
    /// <summary>Идентификатор товара.</summary>
    [BsonElement("product_id")]
    public string ProductId { get; set; } = string.Empty;

    /// <summary>Запрошенное количество.</summary>
    [BsonElement("requested_quantity")]
    public int RequestedQuantity { get; set; }

    /// <summary>Статус позиции (<c>confirmed</c> или <c>unavailable</c>).</summary>
    [BsonElement("status")]
    public string Status { get; set; } = string.Empty;
}

/// <summary>
/// BSON-документ карточки резерва заказа со встроенным массивом <c>lines</c> в коллекции <c>inventory_reservation_views</c>.
/// </summary>
public sealed class MongoInventoryReservationDocument
{
    /// <summary>Идентификатор заказа (первичный ключ <c>_id</c>).</summary>
    [BsonId]
    [BsonElement("_id")]
    public string OrderId { get; set; } = string.Empty;

    /// <summary>Текущий статус резерва.</summary>
    [BsonElement("status")]
    public string Status { get; set; } = string.Empty;

    /// <summary>Срок действия резерва в UTC.</summary>
    [BsonElement("expires_at_utc")]
    public DateTime ExpiresAtUtc { get; set; }

    /// <summary>Встроенные строки резерва (0 реляционных JOIN на чтении).</summary>
    [BsonElement("lines")]
    public List<MongoInventoryReservationLineDocument> Lines { get; set; } = [];

    /// <summary>Монотонная версия проекции.</summary>
    [BsonElement("projection_version")]
    public long ProjectionVersion { get; set; }

    /// <summary>Метка последнего обновления в UTC.</summary>
    [BsonElement("updated_at_utc")]
    public DateTime UpdatedAtUtc { get; set; }

    /// <summary>Преобразует транспортную модель резерва в BSON-документ.</summary>
    public static MongoInventoryReservationDocument From(InventoryReservationDocument source) => new()
    {
        OrderId = source.OrderId.ToString("D"),
        Status = source.Status,
        ExpiresAtUtc = source.ExpiresAtUtc.UtcDateTime,
        Lines = source.Lines.Select(line => new MongoInventoryReservationLineDocument
        {
            ProductId = line.ProductId.ToString("D"),
            RequestedQuantity = line.RequestedQuantity,
            Status = line.Status
        }).ToList(),
        ProjectionVersion = source.ProjectionVersion,
        UpdatedAtUtc = source.UpdatedAtUtc.UtcDateTime
    };

    /// <summary>Преобразует BSON-документ обратно в транспортную модель.</summary>
    public InventoryReservationDocument ToDocument() => new(
        Guid.Parse(OrderId),
        Status,
        new DateTimeOffset(DateTime.SpecifyKind(ExpiresAtUtc, DateTimeKind.Utc)),
        Lines.Select(line => new InventoryReservationLineDocument(
            Guid.Parse(line.ProductId),
            line.RequestedQuantity,
            line.Status)).ToArray(),
        ProjectionVersion,
        new DateTimeOffset(DateTime.SpecifyKind(UpdatedAtUtc, DateTimeKind.Utc)));
}
