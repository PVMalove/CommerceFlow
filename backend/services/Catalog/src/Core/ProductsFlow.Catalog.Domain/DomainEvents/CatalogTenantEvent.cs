using ProductsFlow.Kernel.Domain.Abstractions;

namespace ProductsFlow.Catalog.Domain.DomainEvents;

/// <summary>Добавляет область tenant к контракту публикации события Catalog.</summary>
public sealed class CatalogTenantEvent(IDomainEvent inner, Guid tenantId) : IDomainEvent
{
    /// <inheritdoc />
    public Guid EventId => inner.EventId;

    /// <inheritdoc />
    public DateTimeOffset OccurredOnUtc => inner.OccurredOnUtc;

    /// <inheritdoc />
    public string EventType => inner.EventType;

    /// <inheritdoc />
    public string AggregateType => inner.AggregateType;

    /// <inheritdoc />
    public Guid AggregateId => inner.AggregateId;

    /// <inheritdoc />
    public IReadOnlyDictionary<string, object?> ToPayload() =>
        new Dictionary<string, object?>(inner.ToPayload()) { ["tenant_id"] = tenantId };
}
