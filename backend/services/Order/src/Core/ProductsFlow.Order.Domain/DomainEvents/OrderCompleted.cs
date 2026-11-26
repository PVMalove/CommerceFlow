using ProductsFlow.Order.Domain.Entities;
using ProductsFlow.Order.Domain.Enums;
using ProductsFlow.Order.Domain.Services;
using ProductsFlow.Order.Domain.ValueObjects;

namespace ProductsFlow.Order.Domain.DomainEvents;

/// <summary>
/// Доменное событие успешного завершения заказа после подтверждения списания средств.
/// Содержит Kafka-ready метаданные (<see cref="OrderDomainEvent.PartitionKey"/>, <see cref="OrderDomainEvent.Topic"/>)
/// и снимок оплаченных строк для проекции продаж в Catalog.
/// </summary>
public sealed record OrderCompleted : OrderDomainEvent
{
    /// <summary>
    /// Создаёт событие завершения заказа с явным временем <paramref name="occurredOnUtc"/>.
    /// </summary>
    /// <param name="orderId">Непустой идентификатор заказа.</param>
    /// <param name="causationId">Непустой идентификатор сообщения списания, вызвавшего событие.</param>
    /// <param name="occurredOnUtc">Явная временная метка события в UTC.</param>
    /// <param name="lines">Оплаченные строки заказа (неизменяемый снимок).</param>
    /// <param name="eventId">Опциональный идентификатор события.</param>
    public OrderCompleted(
        OrderId orderId,
        Guid causationId,
        DateTimeOffset occurredOnUtc,
        IReadOnlyList<OrderLine>? lines = null,
        Guid? eventId = null)
        : base(orderId, causationId, occurredOnUtc, OrderEventType.Completed, eventId)
    {
        Lines = lines is null ? [] : lines.ToArray();
    }

    /// <summary>
    /// Оплаченные товарные строки заказа для начисления статистики продаж и аналитики.
    /// </summary>
    public IReadOnlyList<OrderLine> Lines
    {
        get;
        init;
    }

    /// <inheritdoc/>
    public override IReadOnlyDictionary<string, object?> ToPayload()
    {
        var totalAmount = OrderPricingService.CalculateTotal(Lines);
        var totalDecimal = totalAmount.IsSuccess ? totalAmount.Value.Value : 0m;
        var totalKopecksResult = totalAmount.IsSuccess ? totalAmount.Value.ToKopecks() : default;
        var totalKopecks = totalAmount.IsSuccess && totalKopecksResult.IsSuccess ? totalKopecksResult.Value : 0L;

        return new Dictionary<string, object?>
        {
            ["order_id"] = OrderId.Value.ToString("D"),
            ["correlation_id"] = OrderId.Value.ToString("D"),
            ["partition_key"] = PartitionKey,
            ["causation_id"] = CausationId.ToString("D"),
            ["schema_version"] = SchemaVersion,
            ["occurred_at"] = OccurredOnUtc,
            ["total_amount"] = totalDecimal,
            ["total_amount_kopecks"] = totalKopecks,
            ["items"] = Lines.Select(line =>
            {
                var kopecks = line.UnitPriceKopecks();
                return new
                {
                    product_id = line.ProductId.Value,
                    quantity = line.Quantity.Value,
                    unit_price = line.UnitPrice.Value,
                    unit_price_kopecks = kopecks.IsSuccess ? kopecks.Value : 0L
                };
            }).ToArray()
        };
    }
}
