namespace ProductsFlow.Catalog.Contracts.Events;

/// <summary>
/// Интеграционное событие-tombstone <c>product.deleted.v2</c>, публикуемое после удаления товара.
/// </summary>
/// <param name="ProductId">Уникальный идентификатор удалённого товара.</param>
/// <param name="UserId">Идентификатор владельца товара.</param>
/// <param name="SearchRevision">Монотонная ревизия tombstone для предотвращения воскрешения документа в OpenSearch.</param>
/// <param name="OccurredAtUtc">Время удаления в UTC.</param>
public sealed record ProductDeletedV2(
    Guid ProductId,
    Guid UserId,
    long SearchRevision,
    DateTimeOffset OccurredAtUtc);
