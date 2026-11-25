using ProductsFlow.Order.Domain.Enums;

namespace ProductsFlow.Order.Messaging.Kafka;

/// <summary>
/// Канонические имена топиков Apache Kafka, маршрутизация по типу события/команды и формирование ключей партиционирования Order.
/// </summary>
public static class OrderKafkaTopics
{
    /// <summary>
    /// Топик доменных и интеграционных событий заказов (совпадает с <see cref="OrderEventType.DefaultOrderEventsTopic"/>).
    /// </summary>
    public const string OrderEvents = OrderEventType.DefaultOrderEventsTopic;

    /// <summary>
    /// Топик исходящих команд оркестратора саги участникам Inventory и Payment.
    /// </summary>
    public const string SagaCommands = "productsflow.order.saga.commands.v1";

    /// <summary>
    /// Топик входящих ответов участников саги для оркестратора Order.
    /// </summary>
    public const string SagaReplies = "productsflow.order.saga.replies.v1";

    /// <summary>
    /// Суффикс топиков доставок с неисправимыми ошибками (Dead Letter Queue).
    /// </summary>
    public const string DeadLetterSuffix = ".dlq.v1";

    /// <summary>
    /// Формирует детерминированный ключ партиционирования Kafka по идентификатору заказа.
    /// Все сообщения с одинаковым <paramref name="orderId"/> попадают в одну и ту же партицию (строгий FIFO-порядок).
    /// </summary>
    /// <param name="orderId">Непустой идентификатор заказа.</param>
    /// <returns>Строковое представление <paramref name="orderId"/> в формате <c>D</c>.</returns>
    /// <exception cref="ArgumentException"><paramref name="orderId"/> равен <see cref="Guid.Empty"/>.</exception>
    public static string FormatOrderPartitionKey(Guid orderId)
    {
        if (orderId == Guid.Empty)
        {
            throw new ArgumentException("Order identifier must not be empty.", nameof(orderId));
        }

        return orderId.ToString("D");
    }

    /// <summary>
    /// Возвращает имя DLQ-топика для указанного исходного топика.
    /// </summary>
    /// <param name="sourceTopic">Исходный топик Kafka.</param>
    /// <returns>Имя DLQ-топика с суффиксом <see cref="DeadLetterSuffix"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="sourceTopic"/> пуст или состоит из пробелов.</exception>
    public static string DeadLetterTopic(string sourceTopic)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceTopic);
        return sourceTopic.EndsWith(DeadLetterSuffix, StringComparison.Ordinal)
            ? sourceTopic
            : string.Concat(sourceTopic, DeadLetterSuffix);
    }

    /// <summary>
    /// Определяет целевой топик Kafka по каноническому имени события или команды.
    /// </summary>
    /// <param name="eventType">Имя события или команды (например, <c>order.completed.v1</c> или <c>inventory.reserve.v1</c>).</param>
    /// <param name="options">Текущие настройки топиков Kafka.</param>
    /// <returns>Имя целевого топика Kafka.</returns>
    /// <exception cref="ArgumentException"><paramref name="eventType"/> пуст.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> равен <c>null</c>.</exception>
    public static string ResolveTopic(string eventType, OrderKafkaOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventType);
        ArgumentNullException.ThrowIfNull(options);

        if (eventType.StartsWith("inventory.", StringComparison.OrdinalIgnoreCase)
            || eventType.StartsWith("payment.", StringComparison.OrdinalIgnoreCase))
        {
            return options.SagaCommandsTopic;
        }

        return options.OrderEventsTopic;
    }
}
