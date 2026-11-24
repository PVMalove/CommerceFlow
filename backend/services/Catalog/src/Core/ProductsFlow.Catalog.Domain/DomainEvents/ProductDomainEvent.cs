using System.Globalization;
using ProductsFlow.Catalog.Domain.Aggregates;
using ProductsFlow.Catalog.Domain.Enums;
using ProductsFlow.Catalog.Domain.Snapshots;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain.Abstractions;

namespace ProductsFlow.Catalog.Domain.DomainEvents;

/// <summary>
/// Базовый класс закрытой иерархии доменных событий агрегата <see cref="Product"/>.
/// Не использует скрытое системное время и строго разделяет события со снимком и tombstone удаления.
/// </summary>
/// <param name="EventId">Уникальный идентификатор доменного события.</param>
/// <param name="ProductId">Идентификатор товара.</param>
/// <param name="OwnerId">Идентификатор владельца товара.</param>
/// <param name="SearchRevision">Поисковая ревизия товара на момент события.</param>
/// <param name="OccurredOnUtc">Явно зафиксированное время возникновения события в UTC.</param>
public abstract record ProductDomainEvent(
    Guid EventId,
    ProductId ProductId,
    OwnerId OwnerId,
    SearchRevision SearchRevision,
    DateTimeOffset OccurredOnUtc) : IDomainEvent
{
    /// <summary>
    /// Типизированный вид события каталога (Smart Enum).
    /// </summary>
    public abstract ProductEventType EventTypeInfo
    {
        get;
    }

    /// <summary>
    /// Снимок предметного состояния для проекций; для события удаления всегда равен <c>null</c>.
    /// </summary>
    public abstract ProductState? Snapshot
    {
        get;
    }

    /// <inheritdoc/>
    public string EventType => EventTypeInfo.Name;

    /// <inheritdoc/>
    public string AggregateType => Product.AggregateTypeName;

    /// <inheritdoc/>
    public Guid AggregateId => ProductId.Value;

    /// <summary>
    /// Возвращает полезную нагрузку события в формате межсервисного AMQP-контракта.
    /// Для события удаления возвращает строго три поля без данных карточки товара.
    /// </summary>
    /// <returns>Словарь полей межсервисного контракта.</returns>
    public IReadOnlyDictionary<string, object?> ToPayload()
    {
        if (Snapshot is not { } state)
        {
            return new Dictionary<string, object?>(3)
            {
                ["product_id"] = ProductId.Value.ToString(),
                ["user_id"] = OwnerId.Value.ToString(),
                ["search_revision"] = SearchRevision.Value
            };
        }

        return new Dictionary<string, object?>(9)
        {
            ["product_id"] = ProductId.Value.ToString(),
            ["user_id"] = OwnerId.Value.ToString(),
            ["search_revision"] = SearchRevision.Value,
            ["name"] = state.Name.Value,
            ["description"] = state.Description,
            ["category"] = state.Category.Value,
            ["price"] = state.Price.Value,
            ["is_active"] = state.IsActive,
            ["created_at"] = state.CreatedAtUtc.UtcDateTime.ToString(
                "yyyy-MM-dd'T'HH:mm:ss.ffffff",
                CultureInfo.InvariantCulture)
        };
    }
}
