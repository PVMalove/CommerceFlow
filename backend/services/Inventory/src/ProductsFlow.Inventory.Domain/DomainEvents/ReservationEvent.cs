using ProductsFlow.Inventory.Domain.Entities;
using ProductsFlow.Inventory.Domain.ValueObjects;
using ProductsFlow.Kernel.Domain.Abstractions;

namespace ProductsFlow.Inventory.Domain.DomainEvents;

/// <summary>
/// Событие резервирования, выделения или освобождения товаров заказа.
/// </summary>
/// <param name="EventType">Версионированное имя события.</param>
/// <param name="OrderId">Идентификатор заказа.</param>
/// <param name="ExpiresAt">Момент истечения резерва; <c>null</c> означает отсутствие значения.</param>
/// <param name="ConfirmedLines">Подтверждённые позиции резерва.</param>
/// <param name="UnavailableLines">Позиции, для которых не хватило доступного остатка.</param>
/// <param name="Reason">Причина освобождения резерва или возврата товаров; <c>null</c> означает отсутствие значения.</param>
public sealed record ReservationEvent(
    string EventType,
    Guid OrderId,
    DateTimeOffset? ExpiresAt,
    IReadOnlyList<ReservationLine> ConfirmedLines,
    IReadOnlyList<ReservationLine> UnavailableLines,
    ReservationReleaseReason? Reason = null) : IDomainEvent
{
    /// <summary>
    /// Идентификатор доменного события.
    /// </summary>
    public Guid EventId
    {
        get;
    } = Guid.NewGuid();

    /// <summary>
    /// Время возникновения события в UTC.
    /// </summary>
    public DateTimeOffset OccurredOnUtc
    {
        get;
    } = DateTimeOffset.UtcNow;

    /// <summary>
    /// Имя вида агрегата для маршрутизации события.
    /// </summary>
    public string AggregateType => "Reservation";

    /// <summary>
    /// Идентификатор агрегата, породившего событие.
    /// </summary>
    public Guid AggregateId => OrderId;

    private static object[] LinesPayload(IEnumerable<ReservationLine> lines, string quantityKey) => lines.Select(line =>
        (object)new Dictionary<string, object?>
            { ["product_id"] = line.ProductId.ToString(), [quantityKey] = line.Quantity }).ToArray();

    /// <summary>
    /// Возвращает полезную нагрузку события в формате межсервисного контракта.
    /// </summary>
    /// <returns>Набор полей межсервисного контракта события.</returns>
    public IReadOnlyDictionary<string, object?> ToPayload()
    {
        var payload = new Dictionary<string, object?>
        {
            ["order_id"] = OrderId.ToString()
        };
        if (EventType == "inventory.reserved.v1")
        {
            payload["expires_at"] = ExpiresAt!.Value.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffffzzz",
                System.Globalization.CultureInfo.InvariantCulture);
            payload["confirmed_lines"] = LinesPayload(ConfirmedLines, "quantity");
            payload["unavailable_lines"] = LinesPayload(UnavailableLines, "requested_quantity");
        }

        if (EventType == "inventory.allocated.v1")
        {
            payload["allocated_lines"] = LinesPayload(ConfirmedLines, "quantity");
        }

        if (EventType == "inventory.released.v1")
        {
            payload["reason"] = Reason?.ToString().ToLowerInvariant();
            payload["released_lines"] = LinesPayload(ConfirmedLines, "quantity");
        }

        return payload;
    }
}
