using System.ComponentModel.DataAnnotations;

namespace ProductsFlow.Order.Messaging.Kafka;

/// <summary>
/// Параметры подключения, производительности, надёжности и топологии Apache Kafka для микросервиса Order.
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
    /// Топик публикации доменных и интеграционных событий заказов.
    /// </summary>
    [Required]
    public string OrderEventsTopic { get; set; } = OrderKafkaTopics.OrderEvents;

    /// <summary>
    /// Топик отправки исходящих команд саги участникам Inventory и Payment.
    /// </summary>
    [Required]
    public string SagaCommandsTopic { get; set; } = OrderKafkaTopics.SagaCommands;

    /// <summary>
    /// Топик приёма входящих ответов участников саги.
    /// </summary>
    [Required]
    public string SagaRepliesTopic { get; set; } = OrderKafkaTopics.SagaReplies;

    /// <summary>
    /// Таймаут ожидания ответа брокера на запрос продюсера в секундах.
    /// </summary>
    [Range(1, 300)]
    public int RequestTimeoutSeconds { get; set; } = 10;

    /// <summary>
    /// Общий таймаут доставки сообщения продюсером (включая ретраи) в секундах.
    /// </summary>
    [Range(1, 600)]
    public int MessageTimeoutSeconds { get; set; } = 30;

    /// <summary>
    /// Задержка накопления батча продюсера (<c>linger.ms</c>) в миллисекундах.
    /// </summary>
    [Range(0, 1000)]
    public int LingerMs { get; set; } = 5;

    /// <summary>
    /// Максимальный размер батча продюсера (<c>batch.size</c>) в байтах.
    /// </summary>
    [Range(1024, 1_048_576)]
    public int BatchSizeBytes { get; set; } = 65_536;

    /// <summary>
    /// Максимальное число неподтверждённых запросов на соединение (для идемпотентности Kafka &lt;= 5).
    /// </summary>
    [Range(1, 5)]
    public int MaxInFlightRequestsPerConnection { get; set; } = 5;

    /// <summary>
    /// Признак включения идемпотентного продюсера (<c>enable.idempotence</c>, автоматически требует <c>acks=all</c>).
    /// </summary>
    public bool EnableIdempotence { get; set; } = true;

    /// <summary>
    /// Максимальный интервал между вызовами <c>Consume</c> до признания консьюмера зависшим (мс).
    /// </summary>
    [Range(10_000, 1_800_000)]
    public int MaxPollIntervalMs { get; set; } = 300_000;
}
