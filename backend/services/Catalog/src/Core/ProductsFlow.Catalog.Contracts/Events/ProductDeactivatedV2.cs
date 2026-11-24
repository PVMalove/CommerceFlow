namespace ProductsFlow.Catalog.Contracts.Events;

/// <summary>
/// Интеграционное событие <c>product.deactivated.v2</c>, публикуемое после деактивации товара.
/// </summary>
/// <param name="ProductId">Уникальный идентификатор товара.</param>
/// <param name="UserId">Идентификатор владельца товара.</param>
/// <param name="SearchRevision">Монотонная ревизия документа для external versioning в OpenSearch.</param>
/// <param name="OccurredAtUtc">Время наступления события в UTC.</param>
public sealed record ProductDeactivatedV2(
    Guid ProductId,
    Guid UserId,
    long SearchRevision,
    DateTimeOffset OccurredAtUtc);
