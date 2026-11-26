using System.Diagnostics.CodeAnalysis;
using ProductsFlow.Kernel.Domain.Primitives;

namespace ProductsFlow.Order.Domain.Enums;

/// <summary>
/// Smart Enum версионированных типов доменных событий заказа с Kafka-совместимыми метаданными маршрутизации
/// (имя события, целевой топик Apache Kafka и версия схемы).
/// </summary>
public sealed class OrderEventType : Enumeration
{
    /// <summary>
    /// Целевой топик Apache Kafka для доменных событий заказов (ключ партиционирования = <c>OrderId</c>).
    /// </summary>
    public const string DefaultOrderEventsTopic = "productsflow.order.events.v1";

    /// <summary>
    /// Событие успешного завершения заказа после подтверждения списания средств.
    /// </summary>
    public static readonly OrderEventType Completed = new(1, "order.completed.v1", DefaultOrderEventsTopic,
        schemaVersion: 1);

    private OrderEventType(int id, string name, string defaultTopic, int schemaVersion)
        : base(id, name)
    {
        DefaultTopic = defaultTopic;
        SchemaVersion = schemaVersion;
    }

    /// <summary>
    /// Целевой топик Apache Kafka по умолчанию для публикации события из Transactional Outbox.
    /// </summary>
    public string DefaultTopic
    {
        get;
    }

    /// <summary>
    /// Номер версии схемы полезной нагрузки события.
    /// </summary>
    public int SchemaVersion
    {
        get;
    }

    /// <summary>
    /// Возвращает все зарегистрированные типы доменных событий заказа.
    /// </summary>
    /// <returns>Неизменяемый список всех элементов <see cref="OrderEventType"/>.</returns>
    public static IReadOnlyList<OrderEventType> All => GetAll<OrderEventType>();

    /// <summary>
    /// Выполняет поиск типа события по версионированному имени без исключений.
    /// </summary>
    /// <param name="name">Имя события (например, <c>order.completed.v1</c>).</param>
    /// <param name="eventType">Найденный тип события либо <c>null</c>.</param>
    /// <returns><c>true</c>, если тип события найден; иначе <c>false</c>.</returns>
    public static bool TryFromName(string? name, [NotNullWhen(true)] out OrderEventType? eventType) =>
        TryFromName<OrderEventType>(name, out eventType);
}
