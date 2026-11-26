using System.Diagnostics;
using Confluent.Kafka;
using Microsoft.Extensions.Options;
using ProductsFlow.Messaging.Kafka.Configuration;
using ProductsFlow.Messaging.Kafka.Diagnostics;
using ProductsFlow.Messaging.Kafka.Serialization;

namespace ProductsFlow.Messaging.Kafka.Producers;

/// <summary>
/// Платформенный ленивый продюсер Apache Kafka на базе <see cref="IProducer{TKey, TValue}"/> (<c>Confluent.Kafka</c>).
/// Не открывает сетевые соединения при <c>ValidateOnBuild</c>, автоматически прокидывает W3C <c>traceparent</c>,
/// открывает OpenTelemetry-спаны <c>messaging.system=kafka</c> и выполняет <c>Flush</c> при освобождении ресурсов.
/// </summary>
public sealed class ConfluentKafkaProducer : IKafkaProducer, IDisposable
{
    private readonly Func<KafkaClientOptions> optionsAccessor;
    private readonly ActivitySource activitySource;
    private readonly Lazy<IProducer<string, byte[]>> producerLazy;
    private readonly bool ownsProducer;

    /// <summary>
    /// Инициализирует ленивый продюсер поверх <see cref="IOptionsMonitor{TOptions}"/>.
    /// </summary>
    /// <param name="optionsMonitor">Монитор параметров клиента Kafka.</param>
    /// <param name="activitySource">Источник спанов OpenTelemetry (по умолчанию <see cref="KafkaDiagnostics.ActivitySource"/>).</param>
    public ConfluentKafkaProducer(
        IOptionsMonitor<KafkaClientOptions> optionsMonitor,
        ActivitySource? activitySource = null)
        : this(
            () => (optionsMonitor ?? throw new ArgumentNullException(nameof(optionsMonitor))).CurrentValue,
            activitySource)
    {
    }

    /// <summary>
    /// Инициализирует ленивый продюсер с делегатом чтения актуальных <see cref="KafkaClientOptions"/> (для наследников опций сервисов).
    /// </summary>
    /// <param name="optionsAccessor">Делегат получения актуальных параметров клиента Kafka.</param>
    /// <param name="activitySource">Источник спанов OpenTelemetry.</param>
    public ConfluentKafkaProducer(
        Func<KafkaClientOptions> optionsAccessor,
        ActivitySource? activitySource = null)
    {
        this.optionsAccessor = optionsAccessor ?? throw new ArgumentNullException(nameof(optionsAccessor));
        this.activitySource = activitySource ?? KafkaDiagnostics.ActivitySource;
        ownsProducer = true;
        producerLazy = new Lazy<IProducer<string, byte[]>>(
            () => new ProducerBuilder<string, byte[]>(
                KafkaConfigFactory.CreateProducerConfig(this.optionsAccessor())).Build(),
            LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>
    /// Инициализирует продюсер поверх готового <see cref="IProducer{TKey, TValue}"/> (для детерминированных тестов).
    /// </summary>
    /// <param name="producer">Готовый экземпляр <see cref="IProducer{TKey, TValue}"/>.</param>
    /// <param name="optionsAccessor">Делегат получения актуальных параметров клиента Kafka.</param>
    /// <param name="activitySource">Источник спанов OpenTelemetry.</param>
    public ConfluentKafkaProducer(
        IProducer<string, byte[]> producer,
        Func<KafkaClientOptions> optionsAccessor,
        ActivitySource? activitySource = null)
    {
        ArgumentNullException.ThrowIfNull(producer);
        this.optionsAccessor = optionsAccessor ?? throw new ArgumentNullException(nameof(optionsAccessor));
        this.activitySource = activitySource ?? KafkaDiagnostics.ActivitySource;
        ownsProducer = true;
        producerLazy =
            new Lazy<IProducer<string, byte[]>>(() => producer, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <inheritdoc />
    public async Task<DeliveryResult<string, byte[]>> PublishAsync(
        string topic,
        KafkaEnvelope envelope,
        string aggregateIdHeaderName = KafkaHeaders.AggregateId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(topic);
        ArgumentNullException.ThrowIfNull(envelope);

        using var activity = activitySource.StartActivity($"kafka.produce {topic}", ActivityKind.Producer);

        var traceContext = envelope.TraceContext ?? activity?.Id ?? Activity.Current?.Id;
        var enrichedEnvelope = traceContext == envelope.TraceContext
            ? envelope
            : envelope with { TraceContext = traceContext };

        var message = KafkaMessageCodec.Encode(enrichedEnvelope, aggregateIdHeaderName: aggregateIdHeaderName);
        activity?.SetTag("messaging.system", "kafka");
        activity?.SetTag("messaging.destination.name", topic);
        activity?.SetTag("messaging.kafka.message.key", message.Key);
        activity?.SetTag("messaging.message.id", enrichedEnvelope.EventId.ToString("D"));

        try
        {
            var delivery = await producerLazy.Value.ProduceAsync(topic, message, cancellationToken);
            activity?.SetTag("messaging.kafka.destination.partition", delivery.Partition.Value);
            activity?.SetTag("messaging.kafka.message.offset", delivery.Offset.Value);
            return delivery;
        }
        catch (ProduceException<string, byte[]> exception)
        {
            activity?.SetStatus(ActivityStatusCode.Error, exception.Error.Reason);
            throw;
        }
    }

    /// <inheritdoc />
    public async Task<string> PublishDeadLetterAsync(
        string sourceTopic,
        string? partitionKey,
        byte[] rawPayload,
        string reason,
        CancellationToken cancellationToken = default)
    {
        var deadLetterTopic = KafkaHeaders.FormatDeadLetterTopic(sourceTopic);
        var message = KafkaMessageCodec.EncodeDeadLetter(sourceTopic, partitionKey, rawPayload, reason);
        await producerLazy.Value.ProduceAsync(deadLetterTopic, message, cancellationToken);
        return deadLetterTopic;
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
            var flushTimeout = TimeSpan.FromSeconds(Math.Clamp(optionsAccessor().FlushTimeoutSeconds, 1, 60));
            producerLazy.Value.Flush(flushTimeout);
        }
        finally
        {
            producerLazy.Value.Dispose();
        }
    }
}
