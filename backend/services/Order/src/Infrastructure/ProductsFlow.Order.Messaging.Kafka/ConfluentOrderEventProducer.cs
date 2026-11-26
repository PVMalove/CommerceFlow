using System.Diagnostics;
using Confluent.Kafka;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ProductsFlow.Messaging.Kafka.Producers;
using ProductsFlow.Messaging.Kafka.Serialization;

namespace ProductsFlow.Order.Messaging.Kafka;

/// <summary>
/// Продакшен-продюсер Apache Kafka сервиса Order поверх платформенного <see cref="ConfluentKafkaProducer"/> (<c>ProductsFlow.Messaging.Kafka</c>).
/// Добавляет маршрутизацию топиков Order, метрики <see cref="OrderKafkaMetrics"/> и структурированное логирование <see cref="OrderKafkaLog"/>.
/// </summary>
public sealed class ConfluentOrderEventProducer : IOrderEventProducer, IDisposable
{
    private readonly IOptionsMonitor<OrderKafkaOptions> optionsMonitor;
    private readonly OrderKafkaMetrics metrics;
    private readonly ILogger<ConfluentOrderEventProducer> logger;
    private readonly ConfluentKafkaProducer innerProducer;

    /// <summary>
    /// Инициализирует продюсер с ленивым созданием <c>Confluent.Kafka</c> клиента (не открывает сокет при <c>ValidateOnBuild</c>).
    /// </summary>
    /// <param name="optionsMonitor">Монитор параметров подключения и топиков Kafka.</param>
    /// <param name="metrics">Синглтон метрик Kafka.</param>
    /// <param name="logger">Структурированный журнал событий продюсера.</param>
    public ConfluentOrderEventProducer(
        IOptionsMonitor<OrderKafkaOptions> optionsMonitor,
        OrderKafkaMetrics metrics,
        ILogger<ConfluentOrderEventProducer> logger)
    {
        ArgumentNullException.ThrowIfNull(optionsMonitor);
        ArgumentNullException.ThrowIfNull(metrics);
        ArgumentNullException.ThrowIfNull(logger);

        this.optionsMonitor = optionsMonitor;
        this.metrics = metrics;
        this.logger = logger;
        innerProducer = new ConfluentKafkaProducer(
            () => this.optionsMonitor.CurrentValue,
            OrderKafkaDiagnostics.ActivitySource);
    }

    /// <summary>
    /// Внутренний конструктор для детерминированного модульного тестирования с подменным <see cref="IProducer{TKey, TValue}"/>.
    /// </summary>
    internal ConfluentOrderEventProducer(
        IProducer<string, byte[]> producer,
        IOptionsMonitor<OrderKafkaOptions> optionsMonitor,
        OrderKafkaMetrics metrics,
        ILogger<ConfluentOrderEventProducer> logger)
    {
        ArgumentNullException.ThrowIfNull(producer);
        ArgumentNullException.ThrowIfNull(optionsMonitor);
        ArgumentNullException.ThrowIfNull(metrics);
        ArgumentNullException.ThrowIfNull(logger);

        this.optionsMonitor = optionsMonitor;
        this.metrics = metrics;
        this.logger = logger;
        innerProducer = new ConfluentKafkaProducer(
            producer,
            () => this.optionsMonitor.CurrentValue,
            OrderKafkaDiagnostics.ActivitySource);
    }

    /// <inheritdoc />
    public async Task PublishAsync(OrderKafkaEnvelope envelope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        var options = optionsMonitor.CurrentValue;
        var topic = OrderKafkaTopics.ResolveTopic(envelope.EventType, options);
        var platformEnvelope = new KafkaEnvelope(
            envelope.EventId,
            envelope.EventType,
            OrderKafkaTopics.FormatOrderPartitionKey(envelope.OrderId),
            envelope.PayloadJson,
            envelope.OccurredAtUtc,
            envelope.TraceContext);

        var start = Stopwatch.GetTimestamp();
        try
        {
            var delivery = await innerProducer.PublishAsync(
                topic,
                platformEnvelope,
                OrderKafkaMessageCodec.OrderIdHeader,
                cancellationToken);
            var elapsedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;

            metrics.RecordProduced(topic, envelope.EventType, "success", elapsedMs);
            OrderKafkaLog.Produced(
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
            OrderKafkaLog.ProduceFailed(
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
        OrderKafkaLog.RoutedToDeadLetter(logger, sourceTopic, deadLetterTopic, reason);
    }

    /// <inheritdoc />
    public void Dispose() => innerProducer.Dispose();
}
