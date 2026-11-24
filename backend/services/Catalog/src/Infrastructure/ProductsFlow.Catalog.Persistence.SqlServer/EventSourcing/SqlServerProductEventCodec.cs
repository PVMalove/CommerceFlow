using System.Text.Json;
using ProductsFlow.Catalog.Domain.Aggregates;
using ProductsFlow.Catalog.Domain.DomainEvents;
using ProductsFlow.Catalog.Domain.Enums;
using ProductsFlow.Catalog.Domain.Snapshots;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain.Primitives;
using ProductsFlow.Kernel.Platform.EventSourcing;

namespace ProductsFlow.Catalog.Persistence.SqlServer.EventSourcing;

/// <summary>
/// Кодек событий Event Store MS SQL Server на базе <see cref="System.Text.Json"/> Source Generation
/// (<see cref="SqlServerProductEventJsonContext"/>) — без CLR-имён типов и без рефлексии при replay.
/// </summary>
public sealed class SqlServerProductEventCodec
{
    /// <summary>
    /// Кодирует доменные события агрегата в пакет <see cref="PendingEvent"/> для записи в <c>dbo.event_store_events</c>.
    /// </summary>
    /// <param name="changes">Неприменённые доменные события агрегата.</param>
    /// <param name="actorUserId">Идентификатор инициатора операции либо <c>null</c>.</param>
    /// <param name="traceContext">Контекст трассировки W3C либо <c>null</c>.</param>
    /// <returns>Массив закодированных событий в порядке применения.</returns>
    public IReadOnlyList<PendingEvent> Encode(
        IReadOnlyList<ProductDomainEvent> changes,
        Guid? actorUserId = null,
        string? traceContext = null)
    {
        ArgumentNullException.ThrowIfNull(changes);

        var encoded = new PendingEvent[changes.Count];
        for (var index = 0; index < changes.Count; index++)
        {
            var change = changes[index];
            var payload = new SqlServerProductEventData(
                1,
                change.OwnerId.Value,
                change.SearchRevision.Value,
                change.Snapshot is { } snapshot ? ToStateData(snapshot) : null);

            encoded[index] = new PendingEvent(
                change.EventId,
                change.EventType,
                JsonSerializer.Serialize(payload, SqlServerProductEventJsonContext.Default.SqlServerProductEventData),
                change.OccurredOnUtc,
                actorUserId,
                traceContext);
        }

        return encoded;
    }

    /// <summary>
    /// Восстанавливает агрегат <see cref="Product"/> из потока событий MS SQL Server без генерации новых событий.
    /// </summary>
    /// <param name="stream">Согласованный поток событий товара.</param>
    /// <returns>Восстановленный агрегат <see cref="Product"/>.</returns>
    /// <exception cref="InvalidDataException">Поток повреждён или содержит неизвестный тип/схему события.</exception>
    public Product Restore(EventStream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);

        if (stream.Id.AggregateType != Product.AggregateTypeName)
        {
            throw new InvalidDataException("A Product stream is required.");
        }

        if (stream.Version < 1 || stream.Events.Count != stream.Version)
        {
            throw new InvalidDataException("The product stream has missing or unordered versions.");
        }

        try
        {
            var history = new ProductDomainEvent[stream.Events.Count];
            for (var index = 0; index < stream.Events.Count; index++)
            {
                var record = stream.Events[index];
                if (record.Version != index + 1L)
                {
                    throw new InvalidDataException("The product stream has missing or unordered versions.");
                }

                var data = JsonSerializer.Deserialize(
                    record.Event.Data,
                    SqlServerProductEventJsonContext.Default.SqlServerProductEventData);
                if (data is not { SchemaVersion: 1 })
                {
                    throw new InvalidDataException("Unknown product event data schema.");
                }

                history[index] = DeserializeEvent(stream.Id.AggregateId, record, data);
            }

            var product = Product.FromHistory(history);
            if (product.Version != stream.Version)
            {
                throw new InvalidDataException("The product stream version is inconsistent.");
            }

            return product;
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("Stored product event data is malformed.", exception);
        }
    }

    private static ProductDomainEvent DeserializeEvent(
        Guid aggregateId,
        RecordedEvent record,
        SqlServerProductEventData data)
    {
        if (!Enumeration.TryFromName<ProductEventType>(record.Event.EventType, out var eventType))
        {
            throw new InvalidDataException($"Unknown product event type '{record.Event.EventType}'.");
        }

        var productId = ProductId.Create(aggregateId);
        var ownerId = OwnerId.Create(data.UserId);
        var revision = SearchRevision.Create(data.SearchRevision);
        if (productId.IsFailure || ownerId.IsFailure || revision.IsFailure)
        {
            throw new InvalidDataException("Stored product event metadata is invalid.");
        }

        if (eventType == ProductEventType.Deleted)
        {
            if (data.State is not null)
            {
                throw new InvalidDataException("Product deletion event must be a tombstone.");
            }

            return new ProductDeletedEvent(
                record.Event.EventId,
                productId.Value,
                ownerId.Value,
                revision.Value,
                record.Event.OccurredAt);
        }

        if (data.State is null)
        {
            throw new InvalidDataException($"Product event '{eventType.Name}' requires a state snapshot.");
        }

        var state = FromStateData(data.State);

        return eventType.Id switch
        {
            1 => new ProductCreatedEvent(
                record.Event.EventId,
                productId.Value,
                ownerId.Value,
                revision.Value,
                state,
                record.Event.OccurredAt),
            2 => new ProductImportedEvent(
                record.Event.EventId,
                productId.Value,
                ownerId.Value,
                revision.Value,
                state,
                record.Event.OccurredAt),
            3 => new ProductUpdatedEvent(
                record.Event.EventId,
                productId.Value,
                ownerId.Value,
                revision.Value,
                state,
                record.Event.OccurredAt),
            4 => new ProductActivatedEvent(
                record.Event.EventId,
                productId.Value,
                ownerId.Value,
                revision.Value,
                state,
                record.Event.OccurredAt),
            5 => new ProductDeactivatedEvent(
                record.Event.EventId,
                productId.Value,
                ownerId.Value,
                revision.Value,
                state,
                record.Event.OccurredAt),
            _ => throw new InvalidDataException($"Unsupported product event type '{eventType.Name}'.")
        };
    }

    private static SqlServerProductEventStateData ToStateData(ProductState state)
    {
        return new SqlServerProductEventStateData(
            state.Id.Value,
            state.Name.Value,
            state.Description,
            state.Price.Value,
            state.Category.Value,
            state.OwnerId.Value,
            state.IsActive,
            state.SearchRevision.Value,
            state.CreatedAtUtc);
    }

    private static ProductState FromStateData(SqlServerProductEventStateData data)
    {
        var id = ProductId.Create(data.Id);
        var name = ProductName.Create(data.Name);
        var price = ProductPrice.Create(data.Price);
        var category = ProductCategory.Create(data.Category);
        var ownerId = OwnerId.Create(data.UserId);
        var revision = SearchRevision.Create(data.SearchRevision);

        if (id.IsFailure
            || name.IsFailure
            || price.IsFailure
            || category.IsFailure
            || ownerId.IsFailure
            || revision.IsFailure
            || data.Description is null
            || data.CreatedAt == default)
        {
            throw new InvalidDataException("Stored product snapshot violates domain invariants.");
        }

        return new ProductState(
            id.Value,
            name.Value,
            data.Description,
            price.Value,
            category.Value,
            ownerId.Value,
            data.IsActive ? ProductStatus.Active : ProductStatus.Inactive,
            revision.Value,
            data.CreatedAt);
    }
}
