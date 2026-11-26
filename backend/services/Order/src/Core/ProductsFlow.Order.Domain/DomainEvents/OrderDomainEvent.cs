using ProductsFlow.Kernel.Domain.Abstractions;
using ProductsFlow.Order.Domain.Enums;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Domain.DomainEvents;

/// <summary>
/// Базовый закрытый тип доменных событий агрегата <see cref="Aggregates.Order"/> для Transactional Outbox
/// с Kafka-совместимыми метаданными маршрутизации (топик, ключ партиционирования <see cref="PartitionKey"/>,
/// ключ идемпотентности и версия схемы) без зависимостей от клиентских библиотек брокера.
/// </summary>
public abstract record OrderDomainEvent : IDomainEvent
{
    /// <summary>
    /// Инициализирует базовые поля доменного события заказа с обязательным явным временем <paramref name="occurredOnUtc"/>.
    /// </summary>
    /// <param name="orderId">Непустой идентификатор заказа (используется как ключ партиционирования Kafka).</param>
    /// <param name="causationId">Непустой идентификатор сообщения/команды, вызвавшей событие.</param>
    /// <param name="occurredOnUtc">Явная временная метка события в UTC (не <c>default</c>).</param>
    /// <param name="kind">Типизированный вид события заказа.</param>
    /// <param name="eventId">Опциональный идентификатор события (если <c>null</c> — генерируется новый <see cref="Guid"/>).</param>
    /// <exception cref="ArgumentException">Передан пустой идентификатор или <c>default(DateTimeOffset)</c>.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="kind"/> равен <c>null</c>.</exception>
    protected OrderDomainEvent(
        OrderId orderId,
        Guid causationId,
        DateTimeOffset occurredOnUtc,
        OrderEventType kind,
        Guid? eventId = null)
    {
        if (orderId.IsEmpty)
        {
            throw new ArgumentException("Order identifier cannot be empty.", nameof(orderId));
        }

        if (causationId == Guid.Empty)
        {
            throw new ArgumentException("Causation identifier cannot be empty.", nameof(causationId));
        }

        if (occurredOnUtc == default)
        {
            throw new ArgumentException("Event timestamp must be explicitly provided.", nameof(occurredOnUtc));
        }

        ArgumentNullException.ThrowIfNull(kind);

        if (eventId is { } explicitId && explicitId == Guid.Empty)
        {
            throw new ArgumentException("Event identifier cannot be empty.", nameof(eventId));
        }

        EventId = eventId ?? Guid.NewGuid();
        OrderId = orderId;
        CausationId = causationId;
        OccurredOnUtc = occurredOnUtc.ToUniversalTime();
        Kind = kind;
    }

    /// <inheritdoc/>
    public Guid EventId
    {
        get;
    }

    /// <summary>
    /// Строго типизированный идентификатор заказа, породившего событие.
    /// </summary>
    public OrderId OrderId
    {
        get;
    }

    /// <summary>
    /// Идентификатор команды или сообщения, вызвавшего доменное событие.
    /// </summary>
    public Guid CausationId
    {
        get;
    }

    /// <inheritdoc/>
    public DateTimeOffset OccurredOnUtc
    {
        get;
    }

    /// <summary>
    /// Типизированный вид события заказа с целевым топиком и версией схемы.
    /// </summary>
    public OrderEventType Kind
    {
        get;
    }

    /// <inheritdoc/>
    public string EventType => Kind.Name;

    /// <inheritdoc/>
    public string AggregateType => "Order";

    /// <inheritdoc/>
    public Guid AggregateId => OrderId.Value;

    /// <summary>
    /// Целевой топик Apache Kafka для публикации события из outbox.
    /// </summary>
    public string Topic => Kind.DefaultTopic;

    /// <summary>
    /// Ключ партиционирования Apache Kafka (<c>OrderId</c>), гарантирующий строгий FIFO-порядок событий одного заказа.
    /// </summary>
    public string PartitionKey => OrderId.Value.ToString("D");

    /// <summary>
    /// Уникальный ключ идемпотентности события для дедупликации на стороне потребителей (at-least-once).
    /// </summary>
    public string IdempotencyKey => EventId.ToString("D");

    /// <summary>
    /// Номер версии схемы полезной нагрузки события.
    /// </summary>
    public int SchemaVersion => Kind.SchemaVersion;

    /// <inheritdoc/>
    public abstract IReadOnlyDictionary<string, object?> ToPayload();
}
