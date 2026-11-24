using System.Text.Json;
using ProductsFlow.Catalog.Domain.Aggregates;
using ProductsFlow.Catalog.Domain.DomainEvents;
using ProductsFlow.Catalog.Domain.Enums;
using ProductsFlow.Catalog.Domain.Snapshots;
using ProductsFlow.Catalog.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain.Primitives;
using ProductsFlow.Kernel.Platform.EventSourcing;

namespace ProductsFlow.Catalog.Infrastructure.EventSourcing;

/// <summary>
/// Сериализует известные события товара без CLR-имён типов и восстанавливает идентичность сохранённых событий
/// на базе <see cref="System.Text.Json"/> Source Generation (<see cref="PostgresProductEventJsonContext"/>).
/// </summary>
/// <param name="operation">Опциональный контекст инициатора и трассировки текущей операции.</param>
public sealed class ProductEventCodec(CatalogOperationContext? operation = null)
{
    /// <summary>
    /// Преобразует изменения агрегата во внутренние записи истории, используя метаданные привязанного <see cref="CatalogOperationContext"/>.
    /// </summary>
    /// <param name="changes">События в порядке применения к агрегату.</param>
    /// <returns>Пакет с версией внутреннего конверта и метаданными текущей операции.</returns>
    public IReadOnlyList<PendingEvent> Encode(IReadOnlyList<ProductDomainEvent> changes)
    {
        return Encode(changes, operation?.ActorUserId, operation?.TraceContext);
    }

    /// <summary>
    /// Преобразует изменения агрегата во внутренние записи истории без привязки к scoped-состоянию (stateless hot path).
    /// </summary>
    /// <param name="changes">События в порядке применения к агрегату.</param>
    /// <param name="actorUserId">Проверенный идентификатор инициатора операции либо <c>null</c>.</param>
    /// <param name="traceContext">Сериализованный контекст трассировки W3C либо <c>null</c>.</param>
    /// <returns>Пакет с версией внутреннего конверта и метаданными текущей операции.</returns>
    public IReadOnlyList<PendingEvent> Encode(
        IReadOnlyList<ProductDomainEvent> changes,
        Guid? actorUserId,
        string? traceContext)
    {
        ArgumentNullException.ThrowIfNull(changes);

        var encoded = new PendingEvent[changes.Count];
        for (var index = 0; index < changes.Count; index++)
        {
            var change = changes[index];
            var payload = new ProductEventData(
                1,
                change.OwnerId.Value,
                change.SearchRevision.Value,
                change.Snapshot is { } snapshot ? ToStateData(snapshot) : null);

            encoded[index] = new PendingEvent(
                change.EventId,
                change.EventType,
                JsonSerializer.Serialize(payload, PostgresProductEventJsonContext.Default.ProductEventData),
                change.OccurredOnUtc,
                actorUserId,
                traceContext);
        }

        return encoded;
    }

    /// <summary>
    /// Восстанавливает агрегат из полного потока, не создавая новых сообщений outbox.
    /// </summary>
    /// <param name="stream">Поток товара с последовательными версиями.</param>
    /// <returns>Восстановленный товар с подтверждённой версией и пустым буфером изменений.</returns>
    /// <exception cref="InvalidDataException">Поток принадлежит другому виду агрегата, содержит неизвестную схему или некорректные события.</exception>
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
                    PostgresProductEventJsonContext.Default.ProductEventData);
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
        ProductEventData data)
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

    private static ProductEventStateData ToStateData(ProductState state)
    {
        return new ProductEventStateData(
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

    private static ProductState FromStateData(ProductEventStateData data)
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
