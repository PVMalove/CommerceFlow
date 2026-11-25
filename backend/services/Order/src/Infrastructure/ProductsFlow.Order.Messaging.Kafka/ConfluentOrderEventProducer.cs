using System.Diagnostics;
using System.Text;
using Confluent.Kafka;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ProductsFlow.Order.Messaging.Kafka;

/// <summary>
/// Продакшен-продюсер Apache Kafka на базе <see cref="IProducer{TKey, TValue}"/> (<c>Confluent.Kafka</c>).
/// Гарантирует <c>acks=all</c>, идемпотентность, сжатие <c>Lz4</c>, партиционирование по <c>OrderId</c>,
/// распространение W3C <c>traceparent</c>, OpenTelemetry-спаны, метрики <see cref="OrderKafkaMetrics"/> и корректный <c>Flush</c> при остановке.
/// </summary>
public sealed class ConfluentOrderEventProducer : IOrderEventProducer, IDisposable
{
    private readonly IOptionsMonitor<OrderKafkaOptions> optionsMonitor;
    private readonly OrderKafkaMetrics metrics;
    private readonly ILogger<ConfluentOrderEventProducer> logger;
    private readonly Lazy<IProducer<string, byte[]>> producerLazy;
    private readonly bool ownsProducer;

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
        ownsProducer = true;
        producerLazy = new Lazy<IProducer<string, byte[]>>(
            () => new ProducerBuilder<string, byte[]>(
                OrderKafkaConfigFactory.CreateProducerConfig(this.optionsMonitor.CurrentValue)).Build(),
            LazyThreadSafetyMode.ExecutionAndPublication);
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
        ownsProducer = true;
        producerLazy = new Lazy<IProducer<string, byte[]>>(() => producer, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <inheritdoc />
    public async Task PublishAsync(OrderKafkaEnvelope envelope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        var options = optionsMonitor.CurrentValue;
        var topic = OrderKafkaTopics.ResolveTopic(envelope.EventType, options);

        using var activity = OrderKafkaDiagnostics.ActivitySource.StartActivity(
            $"kafka.produce {topic}",
            ActivityKind.Producer);

        var traceContext = envelope.TraceContext ?? activity?.Id ?? Activity.Current?.Id;
        var enrichedEnvelope = traceContext == envelope.TraceContext
            ? envelope
            : envelope with { TraceContext = traceContext };

        var message = OrderKafkaMessageCodec.Encode(enrichedEnvelope);
        activity?.SetTag("messaging.system", "kafka");
        activity?.SetTag("messaging.destination.name", topic);
        activity?.SetTag("messaging.kafka.message.key", message.Key);
        activity?.SetTag("messaging.message.id", enrichedEnvelope.EventId.ToString("D"));

        var start = Stopwatch.GetTimestamp();
        try
        {
            var delivery = await producerLazy.Value.ProduceAsync(topic, message, cancellationToken);
            var elapsedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;

            activity?.SetTag("messaging.kafka.destination.partition", delivery.Partition.Value);
            activity?.SetTag("messaging.kafka.message.offset", delivery.Offset.Value);

            metrics.RecordProduced(topic, enrichedEnvelope.EventType, "success", elapsedMs);
            OrderKafkaLog.Produced(
                logger,
                enrichedEnvelope.EventType,
                enrichedEnvelope.EventId,
                topic,
                delivery.Partition.Value,
                delivery.Offset.Value,
                elapsedMs);
        }
        catch (ProduceException<string, byte[]> exception)
        {
            var elapsedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            activity?.SetStatus(ActivityStatusCode.Error, exception.Error.Reason);
            metrics.RecordProduced(topic, enrichedEnvelope.EventType, "failure", elapsedMs);
            OrderKafkaLog.ProduceFailed(
                logger,
                exception,
                enrichedEnvelope.EventType,
                enrichedEnvelope.EventId,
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
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceTopic);
        ArgumentNullException.ThrowIfNull(rawPayload);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        var deadLetterTopic = OrderKafkaTopics.DeadLetterTopic(sourceTopic);
        var message = new Message<string, byte[]>
        {
            Key = string.IsNullOrWhiteSpace(partitionKey) ? "unknown" : partitionKey,
            Value = rawPayload,
            Headers = new Headers
            {
                { OrderKafkaMessageCodec.SourceTopicHeader, Encoding.UTF8.GetBytes(sourceTopic) },
                { OrderKafkaMessageCodec.DeadLetterReasonHeader, Encoding.UTF8.GetBytes(reason) }
            }
        };

        await producerLazy.Value.ProduceAsync(deadLetterTopic, message, cancellationToken);
        metrics.RecordDeadLetter(sourceTopic, reason);
        OrderKafkaLog.RoutedToDeadLetter(logger, sourceTopic, deadLetterTopic, reason);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (!ownsProducer || !producerLazy.IsValueCreated)
        {
            return;
        }

        try
        {
            producerLazy.Value.Flush(TimeSpan.FromSeconds(5));
        }
        finally
        {
            producerLazy.Value.Dispose();
        }
    }
}
