using ProductsFlow.Inventory.Domain.Enums;
using ProductsFlow.Kernel.Domain.Abstractions;

namespace ProductsFlow.Inventory.Domain.DomainEvents;

/// <summary>
/// Событие изменения общего остатка товара (Kafka-ready: <c>Topic</c> и <c>PartitionKey = ProductId</c>, без скрытого <c>UtcNow</c>).
/// </summary>
/// <param name="ProductId">Идентификатор товара.</param>
/// <param name="Delta">Изменение количества единиц товара; отрицательное значение уменьшает остаток.</param>
/// <param name="QuantityAfter">Общий остаток после корректировки в единицах товара.</param>
/// <param name="OccurredOnUtc">Явное время возникновения события в UTC.</param>
/// <param name="EventId">Идентификатор события (для детерминированных тестов может быть задан явно).</param>
/// <param name="ReservedAfter">Текущий зарезервированный остаток после корректировки (чтобы проекция чтения не обнуляла резервы).</param>
/// <param name="ProjectionVersion">Монотонная версия агрегата остатка для детерминированного порядка проекций (0 — не задана).</param>
public sealed record InventoryAdjusted(
    Guid ProductId,
    int Delta,
    int QuantityAfter,
    DateTimeOffset OccurredOnUtc,
    Guid EventId,
    int ReservedAfter = 0,
    long ProjectionVersion = 0) : IDomainEvent
{
    /// <summary>
    /// Создаёт событие корректировки с автоматической генерацией <see cref="EventId"/>, явной меткой времени и текущим резервом.
    /// </summary>
    /// <param name="productId">Идентификатор товара.</param>
    /// <param name="delta">Величина корректировки.</param>
    /// <param name="quantityAfter">Итоговый общий остаток.</param>
    /// <param name="reservedAfter">Текущий зарезервированный остаток.</param>
    /// <param name="occurredOnUtc">Время возникновения события в UTC.</param>
    public InventoryAdjusted(
        Guid productId,
        int delta,
        int quantityAfter,
        int reservedAfter,
        DateTimeOffset occurredOnUtc)
        : this(productId, delta, quantityAfter, occurredOnUtc, Guid.NewGuid(), reservedAfter)
    {
    }

    /// <summary>
    /// Создаёт событие корректировки с автоматической генерацией <see cref="EventId"/> и явной меткой времени.
    /// </summary>
    /// <param name="productId">Идентификатор товара.</param>
    /// <param name="delta">Величина корректировки.</param>
    /// <param name="quantityAfter">Итоговый остаток.</param>
    /// <param name="occurredOnUtc">Время возникновения события в UTC.</param>
    public InventoryAdjusted(Guid productId, int delta, int quantityAfter, DateTimeOffset occurredOnUtc)
        : this(productId, delta, quantityAfter, occurredOnUtc, Guid.NewGuid(), 0)
    {
    }

    /// <summary>
    /// Smart Enum вида события (<see cref="InventoryEventType.StockAdjusted"/>).
    /// </summary>
    public InventoryEventType EventKind => InventoryEventType.StockAdjusted;

    /// <summary>
    /// Версионированное имя межсервисного события.
    /// </summary>
    public string EventType => EventKind.Name;

    /// <summary>
    /// Целевой топик Apache Kafka для публикации события.
    /// </summary>
    public string Topic => EventKind.Topic;

    /// <summary>
    /// Ключ партиционирования Kafka (<c>ProductId</c> в формате <c>D</c>).
    /// </summary>
    public string PartitionKey => ProductId.ToString("D");

    /// <summary>
    /// Имя вида агрегата для маршрутизации события.
    /// </summary>
    public string AggregateType => EventKind.AggregateType;

    /// <summary>
    /// Идентификатор агрегата, породившего событие.
    /// </summary>
    public Guid AggregateId => ProductId;

    /// <summary>
    /// Возвращает копию события с присвоенной монотонной версией агрегата из PostgreSQL.
    /// </summary>
    /// <param name="projectionVersion">Монотонная версия строки остатка (<c>&gt; 0</c>).</param>
    /// <returns>Событие с установленным <see cref="ProjectionVersion"/>.</returns>
    public InventoryAdjusted WithProjectionVersion(long projectionVersion)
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
            ["product_id"] = ProductId.ToString("D"),
            ["delta"] = Delta,
            ["quantity_after"] = QuantityAfter,
            ["reserved_after"] = ReservedAfter
        };

        if (ProjectionVersion > 0)
        {
            payload["projection_version"] = ProjectionVersion;
        }

        return payload;
    }
}
