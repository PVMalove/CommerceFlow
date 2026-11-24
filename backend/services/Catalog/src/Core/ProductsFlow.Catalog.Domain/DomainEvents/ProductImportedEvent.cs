using ProductsFlow.Catalog.Domain.Enums;
using ProductsFlow.Catalog.Domain.Snapshots;
using ProductsFlow.Catalog.Domain.ValueObjects;

namespace ProductsFlow.Catalog.Domain.DomainEvents;

/// <summary>
/// Событие импорта исходного состояния legacy-товара в поток Event Sourcing (<c>product.imported.v1</c>).
/// Не публикуется повторно в outbox.
/// </summary>
/// <param name="EventId">Уникальный идентификатор события.</param>
/// <param name="ProductId">Идентификатор импортированного товара.</param>
/// <param name="OwnerId">Идентификатор владельца товара.</param>
/// <param name="SearchRevision">Сохранённая поисковая ревизия на момент импорта.</param>
/// <param name="State">Исходный снимок состояния товара.</param>
/// <param name="OccurredOnUtc">Явное время фиксации импорта в UTC.</param>
public sealed record ProductImportedEvent(
    Guid EventId,
    ProductId ProductId,
    OwnerId OwnerId,
    SearchRevision SearchRevision,
    ProductState State,
    DateTimeOffset OccurredOnUtc)
    : ProductDomainEvent(EventId, ProductId, OwnerId, SearchRevision, OccurredOnUtc)
{
    /// <inheritdoc/>
    public override ProductEventType EventTypeInfo => ProductEventType.Imported;

    /// <inheritdoc/>
    public override ProductState? Snapshot => State;
}
