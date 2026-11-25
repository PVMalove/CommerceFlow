namespace ProductsFlow.Order.Messaging.Kafka;

/// <summary>
/// Канонические имена топиков Apache Kafka и правила формирования ключей партиционирования для сервиса Order.
/// </summary>
public static class OrderKafkaTopics
{
    /// <summary>
    /// Топик доменных и интеграционных событий заказов.
    /// </summary>
    public const string OrderEvents = "order.events.v1";

    /// <summary>
    /// Топик исходящих команд оркестратора саги участникам Inventory и Payment.
    /// </summary>
    public const string SagaCommands = "order.saga.commands.v1";

    /// <summary>
    /// Топик входящих ответов участников саги для оркестратора Order.
    /// </summary>
    public const string SagaReplies = "order.saga.replies.v1";

    /// <summary>
    /// Суффикс топиков доставок с неисправимыми ошибками (Dead Letter Queue).
    /// </summary>
    public const string DeadLetterSuffix = ".dlq.v1";

    /// <summary>
    /// Формирует детерминированный ключ партиционирования Kafka по идентификатору заказа.
    /// </summary>
    /// <param name="orderId">Непустой идентификатор заказа.</param>
    /// <returns>Строковое представление <paramref name="orderId"/> в формате <c>D</c> для сохранения порядка событий заказа.</returns>
    /// <exception cref="ArgumentException"><paramref name="orderId"/> равен <see cref="Guid.Empty"/>.</exception>
    public static string FormatOrderPartitionKey(Guid orderId)
    {
        if (orderId == Guid.Empty)
        {
            throw new ArgumentException("Order identifier must not be empty.", nameof(orderId));
        }

        return orderId.ToString("D");
    }
}
