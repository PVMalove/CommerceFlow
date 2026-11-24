namespace ProductsFlow.Catalog.Contracts.Events;

/// <summary>
/// Интеграционное событие <c>product.updated.v2</c>, публикуемое в RabbitMQ после изменения атрибутов товара.
/// </summary>
/// <param name="ProductId">Уникальный идентификатор товара.</param>
/// <param name="UserId">Идентификатор владельца товара.</param>
/// <param name="Name">Актуальное название товара.</param>
/// <param name="Description">Актуальное описание товара.</param>
/// <param name="Price">Актуальная цена товара в рублях.</param>
/// <param name="Category">Актуальная категория товара.</param>
/// <param name="IsActive">Актуальный признак активности товара.</param>
/// <param name="SearchRevision">Монотонная ревизия документа для external versioning в OpenSearch.</param>
/// <param name="OccurredAtUtc">Время наступления события в UTC.</param>
public sealed record ProductUpdatedV2(
    Guid ProductId,
    Guid UserId,
    string Name,
    string Description,
    decimal Price,
    string Category,
    bool IsActive,
    long SearchRevision,
    DateTimeOffset OccurredAtUtc);
