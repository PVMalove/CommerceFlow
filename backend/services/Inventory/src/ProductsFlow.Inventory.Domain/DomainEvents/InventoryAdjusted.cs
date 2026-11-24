using ProductsFlow.Kernel.Domain.Abstractions;

namespace ProductsFlow.Inventory.Domain.DomainEvents;

/// <summary>
/// Событие изменения общего остатка товара.
/// </summary>
/// <param name="ProductId">Идентификатор товара.</param>
/// <param name="Delta">Изменение количества единиц товара; отрицательное значение уменьшает остаток.</param>
/// <param name="QuantityAfter">Общий остаток после корректировки в единицах товара.</param>
public sealed record InventoryAdjusted(Guid ProductId, int Delta, int QuantityAfter) : IDomainEvent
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
    public string EventType => "inventory.adjusted.v1";

    /// <summary>
    /// Имя вида агрегата для маршрутизации события.
    /// </summary>
    public string AggregateType => "Inventory";

    /// <summary>
    /// Идентификатор агрегата, породившего событие.
    /// </summary>
    public Guid AggregateId => ProductId;

    /// <summary>
    /// Возвращает полезную нагрузку события в формате межсервисного контракта.
    /// </summary>
    /// <returns>Набор полей межсервисного контракта события.</returns>
    public IReadOnlyDictionary<string, object?> ToPayload() => new Dictionary<string, object?>
    {
        ["product_id"] = ProductId.ToString(),
        ["delta"] = Delta,
        ["quantity_after"] = QuantityAfter
    };
}
