using ProductsFlow.Kernel.Domain.Primitives;

namespace ProductsFlow.Inventory.Domain.Enums;

/// <summary>
/// Smart Enum канонических доменных событий микросервиса Inventory на базе <see cref="Enumeration"/> (<c>FrozenDictionary</c>, 0 рефлексии).
/// Закрепляет имена событий, типы агрегатов и целевой топик Apache Kafka.
/// </summary>
public sealed class InventoryEventType : Enumeration
{
    /// <summary>
    /// Канонический топик Apache Kafka для доменных событий Inventory.
    /// </summary>
    public const string DefaultInventoryEventsTopic = "productsflow.inventory.events.v1";

    /// <summary>Событие изменения общего складского остатка товара.</summary>
    public static readonly InventoryEventType StockAdjusted =
        new(1, "inventory.adjusted.v1", "Inventory", DefaultInventoryEventsTopic);

    /// <summary>Событие создания активного резерва заказа.</summary>
    public static readonly InventoryEventType ReservationCreated =
        new(2, "inventory.reserved.v1", "Reservation", DefaultInventoryEventsTopic);

    /// <summary>Событие выделения (подтверждения) активного резерва заказа.</summary>
    public static readonly InventoryEventType ReservationAllocated =
        new(3, "inventory.allocated.v1", "Reservation", DefaultInventoryEventsTopic);

    /// <summary>Событие освобождения или истечения резерва заказа.</summary>
    public static readonly InventoryEventType ReservationReleased =
        new(4, "inventory.released.v1", "Reservation", DefaultInventoryEventsTopic);

    /// <summary>
    /// Имя типа агрегата, порождающего событие.
    /// </summary>
    public string AggregateType { get; }

    /// <summary>
    /// Целевой топик Apache Kafka для публикации события.
    /// </summary>
    public string Topic { get; }

    private InventoryEventType(int id, string name, string aggregateType, string topic)
        : base(id, name)
    {
        AggregateType = aggregateType;
        Topic = topic;
    }

    /// <summary>
    /// Пытается найти <see cref="InventoryEventType"/> по каноническому имени события за O(1).
    /// </summary>
    /// <param name="name">Имя события (например, <c>inventory.adjusted.v1</c>).</param>
    /// <param name="eventType">Найденный тип события.</param>
    /// <returns><c>true</c>, если событие известно; иначе <c>false</c>.</returns>
    public static bool TryFromName(string? name, out InventoryEventType? eventType) =>
        TryFromName<InventoryEventType>(name, out eventType);
}
