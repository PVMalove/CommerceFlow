using System.Globalization;
using ProductsFlow.Inventory.Domain.Entities;
using ProductsFlow.Inventory.Domain.Enums;
using ProductsFlow.Inventory.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain.Abstractions;

namespace ProductsFlow.Inventory.Domain.DomainEvents;

/// <summary>
/// Событие резервирования, выделения или освобождения товаров заказа
/// (Kafka-ready: <c>Topic</c> и <c>PartitionKey = OrderId</c>, без скрытого <c>UtcNow</c>).
/// </summary>
/// <param name="EventKind">Типизированный Smart Enum вида события резерва.</param>
/// <param name="OrderId">Идентификатор заказа.</param>
/// <param name="OccurredOnUtc">Явное время возникновения события в UTC.</param>
/// <param name="ExpiresAt">Момент истечения резерва; <c>null</c> для событий выделения/освобождения.</param>
/// <param name="ConfirmedLines">Подтверждённые позиции резерва.</param>
/// <param name="UnavailableLines">Позиции, для которых не хватило доступного остатка.</param>
/// <param name="Reason">Причина освобождения резерва; <c>null</c>, если не применимо.</param>
/// <param name="EventId">Уникальный идентификатор события.</param>
/// <param name="ProjectionVersion">Монотонная версия агрегата резерва для детерминированного порядка проекций (0 — не задана).</param>
public sealed record ReservationEvent(
    InventoryEventType EventKind,
    Guid OrderId,
    DateTimeOffset OccurredOnUtc,
    DateTimeOffset? ExpiresAt,
    IReadOnlyList<ReservationLine> ConfirmedLines,
    IReadOnlyList<ReservationLine> UnavailableLines,
    ReservationReleaseReason? Reason,
    Guid EventId,
    long ProjectionVersion = 0) : IDomainEvent
{
    /// <summary>
    /// Создаёт событие резерва с автоматической генерацией <see cref="EventId"/> и явным временем <paramref name="occurredOnUtc"/>.
    /// </summary>
    /// <param name="eventKind">Вид события резерва.</param>
    /// <param name="orderId">Идентификатор заказа.</param>
    /// <param name="occurredOnUtc">Время возникновения события в UTC.</param>
    /// <param name="expiresAt">Момент истечения резерва.</param>
    /// <param name="confirmedLines">Подтверждённые позиции.</param>
    /// <param name="unavailableLines">Недоступные позиции.</param>
    /// <param name="reason">Причина освобождения.</param>
    public ReservationEvent(
        InventoryEventType eventKind,
        Guid orderId,
        DateTimeOffset occurredOnUtc,
        DateTimeOffset? expiresAt,
        IReadOnlyList<ReservationLine> confirmedLines,
        IReadOnlyList<ReservationLine> unavailableLines,
        ReservationReleaseReason? reason = null)
        : this(eventKind, orderId, occurredOnUtc, expiresAt, confirmedLines, unavailableLines, reason, Guid.NewGuid())
    {
    }

    /// <summary>
    /// Версионированное имя события (например, <c>inventory.reserved.v1</c>).
    /// </summary>
    public string EventType => EventKind.Name;

    /// <summary>
    /// Целевой топик Apache Kafka для публикации события.
    /// </summary>
    public string Topic => EventKind.Topic;

    /// <summary>
    /// Ключ партиционирования Kafka (<c>OrderId</c> в формате <c>D</c>).
    /// </summary>
    public string PartitionKey => OrderId.ToString("D");

    /// <summary>
    /// Имя вида агрегата для маршрутизации события.
    /// </summary>
    public string AggregateType => EventKind.AggregateType;

    /// <summary>
    /// Идентификатор агрегата, породившего событие.
    /// </summary>
    public Guid AggregateId => OrderId;

    private static object[] LinesPayload(IEnumerable<ReservationLine> lines, string quantityKey) => lines.Select(line =>
        (object)new Dictionary<string, object?>
        {
            ["product_id"] = line.ProductId.ToString("D"),
            [quantityKey] = line.Quantity
        }).ToArray();

    /// <summary>
    /// Возвращает копию события с присвоенной монотонной версией агрегата резерва из PostgreSQL.
    /// </summary>
    /// <param name="projectionVersion">Монотонная версия строки резерва (<c>&gt; 0</c>).</param>
    /// <returns>Событие с установленным <see cref="ProjectionVersion"/>.</returns>
    public ReservationEvent WithProjectionVersion(long projectionVersion)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(projectionVersion);
        return this with { ProjectionVersion = projectionVersion };
    }

    /// <summary>
    /// Возвращает полезную нагрузку события в формате межсервисного контракта.
    /// </summary>
    /// <returns>Набор полей межсервисного контракта события.</returns>
    public IReadOnlyDictionary<string, object?> ToPayload()
    {
        var payload = new Dictionary<string, object?>
        {
            ["order_id"] = OrderId.ToString("D")
        };

        if (ProjectionVersion > 0)
        {
            payload["projection_version"] = ProjectionVersion;
        }

        if (EventKind == InventoryEventType.ReservationCreated)
        {
            payload["expires_at"] = ExpiresAt!.Value.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffffzzz", CultureInfo.InvariantCulture);
            payload["confirmed_lines"] = LinesPayload(ConfirmedLines, "quantity");
            payload["unavailable_lines"] = LinesPayload(UnavailableLines, "requested_quantity");
        }
        else if (EventKind == InventoryEventType.ReservationAllocated)
        {
            payload["allocated_lines"] = LinesPayload(ConfirmedLines, "quantity");
        }
        else if (EventKind == InventoryEventType.ReservationReleased)
        {
            payload["reason"] = Reason?.ToString().ToLowerInvariant();
            payload["released_lines"] = LinesPayload(ConfirmedLines, "quantity");
        }

        return payload;
    }
}
