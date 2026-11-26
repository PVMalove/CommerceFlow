using System.Diagnostics;
using System.Text.Json;
using Confluent.Kafka;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Messaging.Kafka.Outbox;
using ProductsFlow.Messaging.Kafka.Producers;
using ProductsFlow.Messaging.Kafka.Serialization;

namespace ProductsFlow.Inventory.Messaging.Kafka;

/// <summary>
/// Контракт публикации событий и DLQ-сообщений микросервиса Inventory в Apache Kafka.
/// </summary>
public interface IInventoryEventProducer
{
    /// <summary>
    /// Публикует конверт <paramref name="envelope"/> в топик доменных событий Inventory.
    /// </summary>
    /// <param name="envelope">Платформенный конверт Kafka.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    Task PublishEventAsync(KafkaEnvelope envelope, CancellationToken cancellationToken = default);

    /// <summary>
    /// Перенаправляет poison-pill сообщение в DLQ-топик.
    /// </summary>
    /// <param name="sourceTopic">Исходный топик.</param>
    /// <param name="partitionKey">Исходный ключ партиционирования.</param>
    /// <param name="rawPayload">Исходные байты сообщения.</param>
    /// <param name="reason">Код причины маршрутизации в DLQ.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    Task PublishDeadLetterAsync(
        string sourceTopic,
        string? partitionKey,
        byte[] rawPayload,
        string reason,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Продюсер Apache Kafka микросервиса Inventory поверх общего <see cref="ConfluentKafkaProducer"/> (<c>ProductsFlow.Messaging.Kafka</c>).
/// </summary>
public sealed class ConfluentInventoryEventProducer : IInventoryEventProducer, IDisposable
{
    private readonly IOptionsMonitor<InventoryKafkaOptions> optionsMonitor;
    private readonly InventoryKafkaMetrics metrics;
    private readonly ILogger<ConfluentInventoryEventProducer> logger;
    private readonly ConfluentKafkaProducer innerProducer;

    /// <summary>
    /// Инициализирует ленивый идемпотентный продюсер Inventory Kafka.
    /// </summary>
    /// <param name="optionsMonitor">Монитор параметров Kafka сервиса Inventory.</param>
    /// <param name="metrics">Синглтон метрик Kafka.</param>
    /// <param name="logger">Структурированный журнал событий продюсера.</param>
    public ConfluentInventoryEventProducer(
        IOptionsMonitor<InventoryKafkaOptions> optionsMonitor,
        InventoryKafkaMetrics metrics,
        ILogger<ConfluentInventoryEventProducer> logger)
    {
        this.optionsMonitor = optionsMonitor ?? throw new ArgumentNullException(nameof(optionsMonitor));
        this.metrics = metrics ?? throw new ArgumentNullException(nameof(metrics));
        this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
        innerProducer = new ConfluentKafkaProducer(
            () => this.optionsMonitor.CurrentValue,
            InventoryKafkaDiagnostics.ActivitySource);
    }

    /// <summary>
    /// Внутренний конструктор для детерминированного модульного тестирования с подменным <see cref="IProducer{TKey, TValue}"/>.
    /// </summary>
    internal ConfluentInventoryEventProducer(
        IProducer<string, byte[]> producer,
        IOptionsMonitor<InventoryKafkaOptions> optionsMonitor,
        InventoryKafkaMetrics metrics,
        ILogger<ConfluentInventoryEventProducer> logger)
    {
        ArgumentNullException.ThrowIfNull(producer);
        this.optionsMonitor = optionsMonitor ?? throw new ArgumentNullException(nameof(optionsMonitor));
        this.metrics = metrics ?? throw new ArgumentNullException(nameof(metrics));
        this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
        innerProducer = new ConfluentKafkaProducer(
            producer,
            () => this.optionsMonitor.CurrentValue,
            InventoryKafkaDiagnostics.ActivitySource);
    }

    /// <inheritdoc />
    public async Task PublishEventAsync(KafkaEnvelope envelope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        var topic = optionsMonitor.CurrentValue.InventoryEventsTopic;
        var start = Stopwatch.GetTimestamp();
        try
        {
            var delivery = await innerProducer.PublishAsync(topic, envelope, KafkaHeaders.AggregateId, cancellationToken);
            var elapsedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;

            metrics.RecordProduced(topic, envelope.EventType, "success", elapsedMs);
            InventoryKafkaLog.Produced(
                logger,
                envelope.EventType,
                envelope.EventId,
                topic,
                delivery.Partition.Value,
                delivery.Offset.Value,
                elapsedMs);
        }
        catch (ProduceException<string, byte[]> exception)
        {
            var elapsedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            metrics.RecordProduced(topic, envelope.EventType, "failure", elapsedMs);
            InventoryKafkaLog.ProduceFailed(
                logger,
                exception,
                envelope.EventType,
                envelope.EventId,
                topic,
                exception.Error.Code.ToString(),
                exception.Error.Reason);
            throw;
        }
    }

    /// <inheritdoc />
    public async Task PublishDeadLetterAsync(
        string sourceTopic,
        string? partitionKey,
        byte[] rawPayload,
        string reason,
        CancellationToken cancellationToken = default)
    {
        var deadLetterTopic = await innerProducer.PublishDeadLetterAsync(
            sourceTopic,
            partitionKey,
            rawPayload,
            reason,
            cancellationToken);

        metrics.RecordDeadLetter(sourceTopic, reason);
        InventoryKafkaLog.RoutedToDeadLetter(logger, sourceTopic, deadLetterTopic, reason);
    }

    /// <inheritdoc />
    public void Dispose() => innerProducer.Dispose();
}

/// <summary>
/// Реализация <see cref="IOutboxTransport"/> для ретрансляции PostgreSQL Outbox микросервиса Inventory в Apache Kafka.
/// </summary>
/// <param name="producer">Продюсер событий Inventory в Apache Kafka.</param>
public sealed class InventoryKafkaOutboxTransport(IInventoryEventProducer producer) : IOutboxTransport
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    /// <inheritdoc />
    public async Task<bool> PublishAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);

        var eventId = KafkaOutboxEventId.CreateDeterministic(message);
        var payload = new Dictionary<string, object?>(message.Payload, StringComparer.Ordinal);
        if (message.Id > 0 && !payload.ContainsKey("outbox_id"))
        {
            payload["outbox_id"] = message.Id;
        }

        var payloadJson = JsonSerializer.Serialize(payload, SerializerOptions);
        var envelope = new KafkaEnvelope(
            eventId,
            message.EventType,
            InventoryKafkaTopics.FormatPartitionKey(message.AggregateId),
            payloadJson,
            message.OccurredAt,
            message.TraceContext);

        try
        {
            await producer.PublishEventAsync(envelope, cancellationToken);
            return true;
        }
        catch (ProduceException<string, byte[]>)
        {
            return false;
        }
    }
}

/// <summary>
/// Модульная регистрация адаптера Apache Kafka микросервиса Inventory.
/// </summary>
public static class Inject
{
    /// <summary>
    /// Регистрирует <see cref="InventoryKafkaOptions"/>, <see cref="InventoryKafkaMetrics"/>,
    /// <see cref="ConfluentInventoryEventProducer"/>, <see cref="InventoryKafkaOutboxTransport"/>
    /// и процессор входящих событий с DLQ <see cref="InventoryKafkaEventProcessor"/>.
    /// </summary>
    /// <param name="services">Контейнер зависимостей.</param>
    /// <param name="configuration">Корневая конфигурация хоста.</param>
    /// <param name="sectionName">Имя секции конфигурации Kafka.</param>
    /// <param name="configureOptions">Опциональное программное переопределение параметров.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddInventoryKafkaMessaging(
        this IServiceCollection services,
        IConfiguration configuration,
        string sectionName = InventoryKafkaOptions.SectionName,
        Action<InventoryKafkaOptions>? configureOptions = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionName);

        services.AddLogging();

        var optionsBuilder = services.AddOptions<InventoryKafkaOptions>()
            .Bind(configuration.GetSection(sectionName))
            .ValidateDataAnnotations()
            .Validate(
                options => !string.IsNullOrWhiteSpace(options.BootstrapServers),
                "InventoryKafka:BootstrapServers must contain at least one broker host:port.")
            .ValidateOnStart();

        if (configureOptions is not null)
        {
            optionsBuilder.Configure(configureOptions);
        }

        services.TryAddSingleton<InventoryKafkaMetrics>();
        services.TryAddSingleton<IInventoryEventProducer, ConfluentInventoryEventProducer>();
        services.TryAddSingleton<IOutboxTransport, InventoryKafkaOutboxTransport>();
        services.TryAddSingleton<InventoryKafkaEventProcessor>();
        return services;
    }
}
