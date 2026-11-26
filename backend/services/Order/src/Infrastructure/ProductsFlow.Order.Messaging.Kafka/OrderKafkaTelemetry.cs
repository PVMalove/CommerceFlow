using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;

namespace ProductsFlow.Order.Messaging.Kafka;

/// <summary>
/// Источник распределённой трассировки OpenTelemetry для публикаций и потребления Apache Kafka.
/// </summary>
public static class OrderKafkaDiagnostics
{
    /// <summary>
    /// Имя <see cref="ActivitySource"/> и <see cref="Meter"/> для подключения в OpenTelemetry.
    /// </summary>
    public const string SourceName = "ProductsFlow.Order.Kafka";

    /// <summary>
    /// Источник спанов <c>messaging.system=kafka</c>.
    /// </summary>
    public static readonly ActivitySource ActivitySource = new(SourceName, "1.0.0");
}

/// <summary>
/// Метрики адаптера Apache Kafka сервиса Order на базе <see cref="Meter"/> и значимого <see cref="TagList"/>.
/// </summary>
public sealed class OrderKafkaMetrics : IDisposable
{
    private readonly Meter meter;
    private readonly Counter<long> produced;
    private readonly Histogram<double> produceDurationMs;
    private readonly Counter<long> consumed;
    private readonly Counter<long> deadLettered;

    /// <summary>
    /// Инициализирует инструменты счётчиков и гистограмм Kafka-адаптера.
    /// </summary>
    public OrderKafkaMetrics()
    {
        meter = new Meter(OrderKafkaDiagnostics.SourceName, "1.0.0");
        produced = meter.CreateCounter<long>(
            name: "order.kafka.produced",
            unit: "{message}",
            description: "Количество опубликованных сообщений Order в Apache Kafka по топикам и исходам.");
        produceDurationMs = meter.CreateHistogram<double>(
            name: "order.kafka.produce_duration_ms",
            unit: "ms",
            description: "Длительность публикации сообщений Order в Apache Kafka в миллисекундах.");
        consumed = meter.CreateCounter<long>(
            name: "order.kafka.consumed",
            unit: "{message}",
            description: "Количество обработанных сообщений ответов саги из Apache Kafka.");
        deadLettered = meter.CreateCounter<long>(
            name: "order.kafka.dlq_routed",
            unit: "{message}",
            description: "Количество сообщений, перенаправленных в DLQ-топик Apache Kafka.");
    }

    /// <summary>
    /// Регистрирует попытку публикации сообщения в топик Kafka.
    /// </summary>
    /// <param name="topic">Целевой топик.</param>
    /// <param name="eventType">Тип события.</param>
    /// <param name="outcome">Исход (<c>success</c> или <c>failure</c>).</param>
    /// <param name="elapsedMs">Длительность ожидания подтверждения брокера (мс).</param>
    public void RecordProduced(string topic, string eventType, string outcome, double elapsedMs)
    {
        var tags = new TagList
        {
            { "topic", topic },
            { "event_type", eventType },
            { "outcome", outcome }
        };

        produced.Add(1, tags);
        produceDurationMs.Record(elapsedMs, tags);
    }

    /// <summary>
    /// Регистрирует обработку входящего сообщения ответа саги.
    /// </summary>
    /// <param name="topic">Исходный топик.</param>
    /// <param name="eventType">Тип события.</param>
    /// <param name="outcome">Исход (<c>success</c> или <c>failure</c>).</param>
    public void RecordConsumed(string topic, string eventType, string outcome)
    {
        var tags = new TagList
        {
            { "topic", topic },
            { "event_type", eventType },
            { "outcome", outcome }
        };

        consumed.Add(1, tags);
    }

    /// <summary>
    /// Регистрирует отправку некорректного сообщения в DLQ-топик.
    /// </summary>
    /// <param name="sourceTopic">Исходный топик.</param>
    /// <param name="reason">Код причины DLQ.</param>
    public void RecordDeadLetter(string sourceTopic, string reason)
    {
        var tags = new TagList
        {
            { "source_topic", sourceTopic },
            { "reason", reason }
        };

        deadLettered.Add(1, tags);
    }

    /// <inheritdoc />
    public void Dispose() => meter.Dispose();
}

/// <summary>
/// Структурированные журналы Kafka-адаптера через <c>[LoggerMessage]</c> (0 боксинга, без секретов).
/// </summary>
internal static partial class OrderKafkaLog
{
    [LoggerMessage(
        EventId = 5101,
        Level = LogLevel.Information,
        Message =
            "Kafka produced {EventType} ({EventId}) to {Topic} [partition={Partition}, offset={Offset}] in {ElapsedMs:F2} ms")]
    internal static partial void Produced(
        ILogger logger,
        string eventType,
        Guid eventId,
        string topic,
        int partition,
        long offset,
        double elapsedMs);

    [LoggerMessage(
        EventId = 5102,
        Level = LogLevel.Warning,
        Message =
            "Kafka produce failed for {EventType} ({EventId}) to {Topic} with broker error {ErrorCode}: {Reason}")]
    internal static partial void ProduceFailed(
        ILogger logger,
        Exception exception,
        string eventType,
        Guid eventId,
        string topic,
        string errorCode,
        string reason);

    [LoggerMessage(
        EventId = 5103,
        Level = LogLevel.Warning,
        Message = "Kafka routed poison message from {SourceTopic} to {DeadLetterTopic} due to {Reason}")]
    internal static partial void RoutedToDeadLetter(
        ILogger logger,
        string sourceTopic,
        string deadLetterTopic,
        string reason);
}
