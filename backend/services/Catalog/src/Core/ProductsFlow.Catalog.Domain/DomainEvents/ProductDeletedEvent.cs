using ProductsFlow.Catalog.Domain.Enums;
using ProductsFlow.Catalog.Domain.Snapshots;
using ProductsFlow.Catalog.Domain.ValueObjects;

namespace ProductsFlow.Catalog.Domain.DomainEvents;

/// <summary>
/// Терминальное tombstone-событие удаления товара (<c>product.deleted.v2</c>).
/// На уровне типов не может содержать поля карточки товара (защита от утечки удалённых данных в поисковый индекс).
/// </summary>
/// <param name="EventId">Уникальный идентификатор события.</param>
/// <param name="ProductId">Идентификатор удалённого товара.</param>
/// <param name="OwnerId">Идентификатор владельца товара.</param>
/// <param name="SearchRevision">Увеличенная поисковая ревизия товара.</param>
/// <param name="OccurredOnUtc">Явное время удаления в UTC.</param>
public sealed record ProductDeletedEvent(
    Guid EventId,
    ProductId ProductId,
    OwnerId OwnerId,
    SearchRevision SearchRevision,
    DateTimeOffset OccurredOnUtc)
    : ProductDomainEvent(EventId, ProductId, OwnerId, SearchRevision, OccurredOnUtc)
{
    /// <inheritdoc/>
    public override ProductEventType EventTypeInfo => ProductEventType.Deleted;

    /// <inheritdoc/>
    public override ProductState? Snapshot => null;
}
