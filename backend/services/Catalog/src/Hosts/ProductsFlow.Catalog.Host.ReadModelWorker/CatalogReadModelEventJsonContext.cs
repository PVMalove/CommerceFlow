using System.Text.Json.Serialization;

namespace ProductsFlow.Catalog.Host.ReadModelWorker;

/// <summary>
/// Source-Gen DTO для событий <c>Catalog</c> (<c>product.*.v2</c>, включая метаданные изображений).
/// </summary>
internal sealed class ReadModelProductEventDto
{
    [JsonPropertyName("tenant_id")]
    public Guid? TenantId
    {
        get;
        init;
    }

    [JsonPropertyName("product_id")]
    public Guid? ProductId
    {
        get;
        init;
    }

    [JsonPropertyName("id")]
    public Guid? Id
    {
        get;
        init;
    }

    [JsonPropertyName("user_id")]
    public Guid? UserId
    {
        get;
        init;
    }

    [JsonPropertyName("name")]
    public string? Name
    {
        get;
        init;
    }

    [JsonPropertyName("description")]
    public string? Description
    {
        get;
        init;
    }

    [JsonPropertyName("category")]
    public string? Category
    {
        get;
        init;
    }

    [JsonPropertyName("price")]
    public decimal? Price
    {
        get;
        init;
    }

    [JsonPropertyName("is_active")]
    public bool? IsActive
    {
        get;
        init;
    }

    [JsonPropertyName("search_revision")]
    public int? SearchRevision
    {
        get;
        init;
    }

    [JsonPropertyName("created_at")]
    public DateTimeOffset? CreatedAt
    {
        get;
        init;
    }

    [JsonPropertyName("created_at_utc")]
    public DateTimeOffset? CreatedAtUtc
    {
        get;
        init;
    }

    [JsonPropertyName("occurred_at")]
    public DateTimeOffset? OccurredAt
    {
        get;
        init;
    }

    [JsonPropertyName("s3_key")]
    public string? S3Key
    {
        get;
        init;
    }

    [JsonPropertyName("image_s3_key")]
    public string? ImageS3Key
    {
        get;
        init;
    }

    [JsonPropertyName("updated_at")]
    public DateTimeOffset? UpdatedAt
    {
        get;
        init;
    }
}

/// <summary>
/// Source-Gen DTO для событий склада <c>Inventory</c> (<c>inventory.*.v1</c>).
/// </summary>
internal sealed class ReadModelInventoryEventDto
{
    [JsonPropertyName("product_id")]
    public Guid? ProductId
    {
        get;
        init;
    }

    [JsonPropertyName("available_stock")]
    public int? AvailableStock
    {
        get;
        init;
    }

    [JsonPropertyName("available")]
    public int? Available
    {
        get;
        init;
    }

    [JsonPropertyName("reserved_stock")]
    public int? ReservedStock
    {
        get;
        init;
    }

    [JsonPropertyName("reserved")]
    public int? Reserved
    {
        get;
        init;
    }

    [JsonPropertyName("version")]
    public long? Version
    {
        get;
        init;
    }

    [JsonPropertyName("outbox_id")]
    public long? OutboxId
    {
        get;
        init;
    }
}

/// <summary>
/// Позиция товара внутри события завершённого заказа <c>order.completed.v1</c>.
/// </summary>
internal sealed class ReadModelOrderItemDto
{
    [JsonPropertyName("product_id")]
    public Guid? ProductId
    {
        get;
        init;
    }

    [JsonPropertyName("quantity")]
    public int? Quantity
    {
        get;
        init;
    }
}

/// <summary>
/// Source-Gen DTO для события завершённой продажи <c>Order</c> (<c>order.completed.v1</c>).
/// Поддерживает как плоскую карточку одного товара, так и массив позиций <c>items[]</c>.
/// </summary>
internal sealed class ReadModelOrderEventDto
{
    [JsonPropertyName("product_id")]
    public Guid? ProductId
    {
        get;
        init;
    }

    [JsonPropertyName("quantity")]
    public int? Quantity
    {
        get;
        init;
    }

    [JsonPropertyName("items")]
    public ReadModelOrderItemDto[]? Items
    {
        get;
        init;
    }

    [JsonPropertyName("completed_at")]
    public DateTimeOffset? CompletedAt
    {
        get;
        init;
    }

    [JsonPropertyName("occurred_at")]
    public DateTimeOffset? OccurredAt
    {
        get;
        init;
    }

    [JsonPropertyName("version")]
    public long? Version
    {
        get;
        init;
    }

    [JsonPropertyName("outbox_id")]
    public long? OutboxId
    {
        get;
        init;
    }
}

/// <summary>
/// Source-generated JSON-контекст для всех 4 источников кросс-сервисной Read-Model БД (0 runtime-рефлексии).
/// </summary>
[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, MaxDepth = 16)]
[JsonSerializable(typeof(ReadModelProductEventDto))]
[JsonSerializable(typeof(ReadModelInventoryEventDto))]
[JsonSerializable(typeof(ReadModelOrderEventDto))]
internal sealed partial class CatalogReadModelEventJsonContext : JsonSerializerContext;
