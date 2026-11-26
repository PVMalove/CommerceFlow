using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;

namespace ProductsFlow.Inventory.Messaging.Kafka;

/// <summary>
/// Источник OpenTelemetry-трассировки для адаптера Apache Kafka микросервиса Inventory.
/// </summary>
public static class InventoryKafkaDiagnostics
{
    /// <summary>
    /// Каноническое имя <see cref="ActivitySource"/> и <see cref="Meter"/> Inventory Kafka.
    /// </summary>
    public const string SourceName = "ProductsFlow.Inventory.Kafka";

    /// <summary>
    /// Источник спанов <c>messaging.system=kafka</c> микросервиса Inventory.
    /// </summary>
    public static readonly ActivitySource ActivitySource = new(SourceName, "1.0.0");
}

/// <summary>
/// Метрики адаптера Apache Kafka микросервиса Inventory на базе <see cref="Meter"/> и стекового <see cref="TagList"/>.
/// </summary>
public sealed class InventoryKafkaMetrics : IDisposable
{
    private readonly Meter meter;
    private readonly Counter<long> produced;
    private readonly Histogram<double> produceDurationMs;
    private readonly Counter<long> consumed;
    private readonly Counter<long> deadLettered;

    /// <summary>
    /// Инициализирует счётчики и гистограммы адаптера Kafka Inventory.
    /// </summary>
    public InventoryKafkaMetrics()
    {
        meter = new Meter(InventoryKafkaDiagnostics.SourceName, "1.0.0");
        produced = meter.CreateCounter<long>(
            name: "inventory.kafka.produced",
            unit: "{message}",
            description: "Количество опубликованных сообщений Inventory в Apache Kafka.");
        produceDurationMs = meter.CreateHistogram<double>(
            name: "inventory.kafka.produce_duration_ms",
            unit: "ms",
            description: "Длительность публикации сообщений Inventory в Apache Kafka в миллисекундах.");
        consumed = meter.CreateCounter<long>(
            name: "inventory.kafka.consumed",
            unit: "{message}",
            description: "Количество обработанных событий Inventory из Apache Kafka.");
        deadLettered = meter.CreateCounter<long>(
            name: "inventory.kafka.dlq_routed",
            unit: "{message}",
            description: "Количество poison-pill сообщений Inventory, перенаправленных в DLQ.");
    }

    /// <summary>Фиксирует публикацию сообщения в Kafka.</summary>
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

    /// <summary>Фиксирует обработку входящего сообщения из Kafka.</summary>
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

    /// <summary>Фиксирует отправку poison-pill сообщения в DLQ.</summary>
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
/// Структурированные журналы Kafka-адаптера Inventory через <c>[LoggerMessage]</c> (0 боксинга).
/// </summary>
internal static partial class InventoryKafkaLog
{
    [LoggerMessage(
        EventId = 6401,
        Level = LogLevel.Information,
        Message = "Inventory Kafka produced {EventType} ({EventId}) to {Topic} [partition={Partition}, offset={Offset}] in {ElapsedMs:F2} ms")]
    internal static partial void Produced(
        ILogger logger,
        string eventType,
        Guid eventId,
        string topic,
        int partition,
        long offset,
        double elapsedMs);

    [LoggerMessage(
        EventId = 6402,
        Level = LogLevel.Warning,
        Message = "Inventory Kafka produce failed for {EventType} ({EventId}) to {Topic} with broker error {ErrorCode}: {Reason}")]
    internal static partial void ProduceFailed(
        ILogger logger,
        Exception exception,
        string eventType,
        Guid eventId,
        string topic,
        string errorCode,
        string reason);

    [LoggerMessage(
        EventId = 6403,
        Level = LogLevel.Warning,
        Message = "Inventory Kafka routed poison message from {SourceTopic} to {DeadLetterTopic} due to {Reason}")]
    internal static partial void RoutedToDeadLetter(
        ILogger logger,
        string sourceTopic,
        string deadLetterTopic,
        string reason);
}
