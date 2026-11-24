using ProductsFlow.Catalog.Domain.Enums;
using ProductsFlow.Catalog.Domain.Snapshots;
using ProductsFlow.Catalog.Domain.ValueObjects;

namespace ProductsFlow.Catalog.Domain.DomainEvents;

/// <summary>
/// Событие изменения атрибутов карточки товара без смены активности (<c>product.updated.v2</c>).
/// </summary>
/// <param name="EventId">Уникальный идентификатор события.</param>
/// <param name="ProductId">Идентификатор товара.</param>
/// <param name="OwnerId">Идентификатор владельца товара.</param>
/// <param name="SearchRevision">Увеличенная поисковая ревизия товара.</param>
/// <param name="State">Обновлённый снимок товара для проекций.</param>
/// <param name="OccurredOnUtc">Явное время обновления в UTC.</param>
public sealed record ProductUpdatedEvent(
    Guid EventId,
    ProductId ProductId,
    OwnerId OwnerId,
    SearchRevision SearchRevision,
    ProductState State,
    DateTimeOffset OccurredOnUtc)
    : ProductDomainEvent(EventId, ProductId, OwnerId, SearchRevision, OccurredOnUtc)
{
    /// <inheritdoc/>
    public override ProductEventType EventTypeInfo => ProductEventType.Updated;

    /// <inheritdoc/>
    public override ProductState? Snapshot => State;
}
