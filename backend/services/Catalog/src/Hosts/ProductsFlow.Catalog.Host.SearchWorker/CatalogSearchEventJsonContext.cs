using System.Text.Json.Serialization;

namespace ProductsFlow.Catalog.Host.SearchWorker;

/// <summary>
/// Source-Gen DTO для входящих событий <c>product.*.v2</c> из RabbitMQ (совместим с C# и Python Outbox).
/// </summary>
internal sealed class ProductEventPayloadDto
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
}

/// <summary>
/// Source-generated JSON-контекст для событий очереди <c>catalog.search-events</c> (0 runtime-рефлексии).
/// </summary>
[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, MaxDepth = 16)]
[JsonSerializable(typeof(ProductEventPayloadDto))]
internal sealed partial class CatalogSearchEventJsonContext : JsonSerializerContext;
