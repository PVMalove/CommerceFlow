using System.Text.Json.Serialization;

namespace ProductsFlow.Catalog.Search;

/// <summary>
/// DTO кэшируемой в Redis первой страницы поиска (строго без <c>ImageUrl</c>, чтобы не кэшировать истекающие S3-ссылки).
/// </summary>
internal sealed record CachedSearchPageDto(
    IReadOnlyList<CachedSearchItemDto> Items,
    string? NextCursor,
    bool HasMore);

/// <summary>
/// DTO карточки товара внутри кэша Redis.
/// </summary>
internal sealed record CachedSearchItemDto(
    Guid Id,
    string Name,
    string Description,
    decimal Price,
    string Category,
    Guid UserId,
    bool IsActive);

/// <summary>
/// Документ товара в индексе OpenSearch (совместим с Python <c>opensearch.py</c>).
/// </summary>
internal sealed record OpenSearchProductDocument(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("user_id")]
    Guid UserId,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("description")]
    string Description,
    [property: JsonPropertyName("category")]
    string Category,
    [property: JsonPropertyName("price")] decimal Price,
    [property: JsonPropertyName("is_active")]
    bool IsActive,
    [property: JsonPropertyName("owner_is_active")]
    bool OwnerIsActive,
    [property: JsonPropertyName("created_at")]
    DateTimeOffset CreatedAt);

/// <summary>
/// Source-generated JSON-контекст для Redis-кэша и документов OpenSearch (0 рефлексии на горячем пути).
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(CachedSearchPageDto))]
[JsonSerializable(typeof(OpenSearchProductDocument))]
internal sealed partial class CatalogSearchJsonContext : JsonSerializerContext;
