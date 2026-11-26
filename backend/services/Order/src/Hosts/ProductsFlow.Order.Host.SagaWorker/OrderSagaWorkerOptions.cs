using System.ComponentModel.DataAnnotations;

namespace ProductsFlow.Order.Host.SagaWorker;

/// <summary>
/// Параметры воркера оркестрации саги заказов (<c>Host.SagaWorker</c>):
/// подключение к базе данных саги, брокеру RabbitMQ, консьюмеру ответов Apache Kafka и настройки таймаутов.
/// </summary>
public sealed class OrderSagaWorkerOptions
{
    /// <summary>
    /// Имя секции конфигурации по умолчанию.
    /// </summary>
    public const string SectionName = "OrderSagaWorker";

    /// <summary>
    /// Строка подключения к PostgreSQL для состояния, inbox и outbox саги; не подлежит логированию.
    /// </summary>
    [Required]
    public string ConnectionString
    {
        get;
        set;
    } = string.Empty;

    /// <summary>
    /// Абсолютный AMQP(S)-адрес брокера RabbitMQ без учётных данных.
    /// </summary>
    [Required]
    public Uri? RabbitMqAddress
    {
        get;
        set;
    }

    /// <summary>
    /// Имя пользователя RabbitMQ.
    /// </summary>
    [Required]
    public string RabbitMqUsername
    {
        get;
        set;
    } = string.Empty;

    /// <summary>
    /// Пароль пользователя RabbitMQ; исключён из журналов.
    /// </summary>
    [Required]
    public string RabbitMqPassword
    {
        get;
        set;
    } = string.Empty;

    /// <summary>
    /// Время ожидания ответа участника саги до запуска компенсации или сверки в секундах.
    /// </summary>
    [Range(1, 3600)]
    public int OperationTimeoutSeconds
    {
        get;
        set;
    } = 300;

    /// <summary>
    /// Интервал опроса просроченных таймеров саги в секундах.
    /// </summary>
    [Range(1, 300)]
    public int TimeoutPollIntervalSeconds
    {
        get;
        set;
    } = 5;

    /// <summary>
    /// Максимальное число просроченных саг, обрабатываемых за один цикл.
    /// </summary>
    [Range(1, 1000)]
    public int TimeoutBatchSize
    {
        get;
        set;
    } = 100;

    /// <summary>
    /// Признак активации фонового консьюмера ответов саги из Apache Kafka (<c>productsflow.order.saga.replies.v1</c>).
    /// </summary>
    public bool EnableKafkaReplyConsumer
    {
        get;
        set;
    }

    /// <summary>
    /// Таймаут одного цикла <c>Consume</c> консьюмера Kafka в миллисекундах.
    /// </summary>
    [Range(50, 10_000)]
    public int KafkaConsumeTimeoutMilliseconds
    {
        get;
        set;
    } = 500;
}
