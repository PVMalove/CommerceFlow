using System.ComponentModel.DataAnnotations;

namespace ProductsFlow.Order.Messaging.Kafka;

/// <summary>
/// Целевые параметры подключения и топологии Apache Kafka для микросервиса Order.
/// </summary>
public sealed class OrderKafkaOptions
{
    /// <summary>
    /// Имя секции конфигурации по умолчанию.
    /// </summary>
    public const string SectionName = "OrderKafka";

    /// <summary>
    /// Список брокеров Apache Kafka (<c>host:port</c> через запятую).
    /// </summary>
    [Required]
    public string BootstrapServers { get; set; } = string.Empty;

    /// <summary>
    /// Идентификатор клиента Kafka для трассировки и квот брокера.
    /// </summary>
    [Required]
    public string ClientId { get; set; } = "order-service";

    /// <summary>
    /// Идентификатор consumer group оркестратора саги Order.
    /// </summary>
    [Required]
    public string ConsumerGroupId { get; set; } = "order-saga-orchestrator";

    /// <summary>
    /// Топик публикации событий заказов.
    /// </summary>
    [Required]
    public string OrderEventsTopic { get; set; } = OrderKafkaTopics.OrderEvents;

    /// <summary>
    /// Топик отправки команд саги.
    /// </summary>
    [Required]
    public string SagaCommandsTopic { get; set; } = OrderKafkaTopics.SagaCommands;

    /// <summary>
    /// Топик приёма ответов участников саги.
    /// </summary>
    [Required]
    public string SagaRepliesTopic { get; set; } = OrderKafkaTopics.SagaReplies;

    /// <summary>
    /// Таймаут ожидания подтверждения запроса брокером в секундах.
    /// </summary>
    [Range(1, 300)]
    public int RequestTimeoutSeconds { get; set; } = 10;

    /// <summary>
    /// Признак включения идемпотентного продюсера (<c>enable.idempotence</c>).
    /// </summary>
    public bool EnableIdempotence { get; set; } = true;
}
