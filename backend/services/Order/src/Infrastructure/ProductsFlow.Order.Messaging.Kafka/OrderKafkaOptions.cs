using System.ComponentModel.DataAnnotations;
using ProductsFlow.Messaging.Kafka.Configuration;

namespace ProductsFlow.Order.Messaging.Kafka;

/// <summary>
/// Параметры подключения, производительности, надёжности и топологии Apache Kafka для микросервиса Order.
/// Наследует общие платформенные настройки из <see cref="KafkaClientOptions"/> (<c>ProductsFlow.Messaging.Kafka</c>).
/// </summary>
public sealed class OrderKafkaOptions : KafkaClientOptions
{
    /// <summary>
    /// Имя секции конфигурации по умолчанию.
    /// </summary>
    public const string SectionName = "OrderKafka";

    /// <summary>
    /// Инициализирует параметры Kafka с идентификаторами клиента и consumer group сервиса Order.
    /// </summary>
    public OrderKafkaOptions()
    {
        ClientId = "order-service";
        ConsumerGroupId = "order-saga-orchestrator";
    }

    /// <summary>
    /// Топик публикации доменных и интеграционных событий заказов.
    /// </summary>
    [Required]
    public string OrderEventsTopic
    {
        get;
        set;
    } = OrderKafkaTopics.OrderEvents;

    /// <summary>
    /// Топик отправки исходящих команд саги участникам Inventory и Payment.
    /// </summary>
    [Required]
    public string SagaCommandsTopic
    {
        get;
        set;
    } = OrderKafkaTopics.SagaCommands;

    /// <summary>
    /// Топик приёма входящих ответов участников саги.
    /// </summary>
    [Required]
    public string SagaRepliesTopic
    {
        get;
        set;
    } = OrderKafkaTopics.SagaReplies;
}
