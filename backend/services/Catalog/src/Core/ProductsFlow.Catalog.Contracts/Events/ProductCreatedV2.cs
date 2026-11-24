namespace ProductsFlow.Catalog.Contracts.Events;

/// <summary>
/// Интеграционное событие <c>product.created.v2</c>, публикуемое в RabbitMQ после создания товара.
/// </summary>
/// <param name="ProductId">Уникальный идентификатор товара.</param>
/// <param name="UserId">Идентификатор владельца товара.</param>
/// <param name="Name">Название товара.</param>
/// <param name="Description">Описание товара.</param>
/// <param name="Price">Цена товара в рублях.</param>
/// <param name="Category">Категория товара.</param>
/// <param name="IsActive">Признак активности товара на витрине.</param>
/// <param name="SearchRevision">Монотонная ревизия документа для external versioning в OpenSearch.</param>
/// <param name="OccurredAtUtc">Время наступления события в UTC.</param>
public sealed record ProductCreatedV2(
    Guid ProductId,
    Guid UserId,
    string Name,
    string Description,
    decimal Price,
    string Category,
    bool IsActive,
    long SearchRevision,
    DateTimeOffset OccurredAtUtc);
