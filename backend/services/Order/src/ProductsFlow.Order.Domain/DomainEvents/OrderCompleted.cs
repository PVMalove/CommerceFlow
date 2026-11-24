using ProductsFlow.Kernel.Domain.Abstractions;

namespace ProductsFlow.Order.Domain.DomainEvents;

/// <summary>
/// Событие успешного завершения заказа после подтверждения списания.
/// </summary>
/// <param name="OrderId">Идентификатор заказа.</param>
/// <param name="CausationId">Идентификатор сообщения, вызвавшего событие или команду.</param>
public sealed record OrderCompleted(Guid OrderId, Guid CausationId) : IDomainEvent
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
    /// Версионированное имя межсервисного события.
    /// </summary>
    public string EventType => "order.completed.v1";

    /// <summary>
    /// Имя вида агрегата для маршрутизации события.
    /// </summary>
    public string AggregateType => "Order";

    /// <summary>
    /// Идентификатор агрегата, породившего событие.
    /// </summary>
    public Guid AggregateId => OrderId;

    /// <summary>
    /// Возвращает полезную нагрузку события в формате межсервисного контракта.
    /// </summary>
    /// <returns>Набор полей межсервисного контракта события.</returns>
    public IReadOnlyDictionary<string, object?> ToPayload() => new Dictionary<string, object?>
    {
        ["order_id"] = OrderId.ToString(),
        ["correlation_id"] = OrderId.ToString(),
        ["caausation_id"] = CausationId.ToString()
    };
}
