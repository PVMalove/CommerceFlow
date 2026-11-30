using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;

namespace ProductsFlow.Inventory.ReadModel.MongoDb;

/// <summary>
/// Метрики документной Read-Model БД MongoDB для Inventory на базе <see cref="Meter"/> и стекового <see cref="TagList"/>.
/// </summary>
public sealed class InventoryMongoMetrics : IDisposable
{
    /// <summary>
    /// Каноническое имя <see cref="Meter"/> для подключения в OpenTelemetry / Prometheus.
    /// </summary>
    public const string MeterName = "ProductsFlow.Inventory.MongoDb";

    private readonly Meter meter;
    private readonly Counter<long> operations;
    private readonly Counter<long> staleSkipped;
    private readonly Counter<long> duplicateKeyRetries;
    private readonly Histogram<double> operationDurationMs;
    private readonly Histogram<double> projectionLagMs;

    /// <summary>
    /// Инициализирует счётчики операций, повторов duplicate-key и гистограммы задержки проекций MongoDB Read-Model.
    /// </summary>
    public InventoryMongoMetrics()
    {
        meter = new Meter(MeterName, "1.0.0");
        operations = meter.CreateCounter<long>(
            name: "inventory.mongo.operations",
            unit: "{operation}",
            description: "Количество операций чтения/записи в MongoDB Read-Model БД Inventory.");
        staleSkipped = meter.CreateCounter<long>(
            name: "inventory.mongo.stale_skipped",
            unit: "{event}",
            description: "Количество устаревших/дублированных проекций, отброшенных по watermark ProjectionVersion.");
        duplicateKeyRetries = meter.CreateCounter<long>(
            name: "inventory.mongo.duplicate_key_retries",
            unit: "{retry}",
            description: "Количество повторных условных upsert после конкурентного duplicate-key (E11000).");
        operationDurationMs = meter.CreateHistogram<double>(
            name: "inventory.mongo.operation_duration_ms",
            unit: "ms",
            description: "Длительность операций чтения/записи MongoDB Read-Model в миллисекундах.");
        projectionLagMs = meter.CreateHistogram<double>(
            name: "inventory.mongo.projection_lag_ms",
            unit: "ms",
            description: "Сквозная задержка от возникновения события в PostgreSQL до записи проекции в MongoDB.");
    }

    /// <summary>
    /// Фиксирует операцию над коллекцией MongoDB.
    /// </summary>
    /// <param name="collection">Логическое имя коллекции (<c>stock</c> или <c>reservation</c>).</param>
    /// <param name="operation">Операция (<c>get</c>, <c>upsert</c>, <c>indexes</c>).</param>
    /// <param name="outcome">Исход (<c>success</c>, <c>stale_skipped</c>, <c>duplicate_key_retry</c>, <c>failure</c>).</param>
    /// <param name="durationMilliseconds">Опциональная длительность операции в миллисекундах.</param>
    public void RecordOperation(
        string collection,
        string operation,
        string outcome,
        double? durationMilliseconds = null)
    {
        var tags = new TagList
        {
            { "collection", collection },
            { "operation", operation },
            { "outcome", outcome }
        };

        operations.Add(1, tags);
        if (outcome == "stale_skipped")
        {
            staleSkipped.Add(1, tags);
        }
        else if (outcome == "duplicate_key_retry")
        {
            duplicateKeyRetries.Add(1, tags);
        }

        if (durationMilliseconds.HasValue)
        {
            operationDurationMs.Record(Math.Max(0, durationMilliseconds.Value), tags);
        }
    }

    /// <summary>
    /// Фиксирует сквозную задержку (commit → MongoDB projection) в миллисекундах.
    /// </summary>
    /// <param name="collection">Логическое имя коллекции (<c>stock</c> или <c>reservation</c>).</param>
    /// <param name="lagMilliseconds">Измеренная задержка в миллисекундах.</param>
    public void RecordProjectionLag(string collection, double lagMilliseconds)
    {
        var tags = new TagList { { "collection", collection } };
        projectionLagMs.Record(Math.Max(0, lagMilliseconds), tags);
    }

    /// <inheritdoc />
    public void Dispose() => meter.Dispose();
}

/// <summary>
/// Структурированные журналы адаптера MongoDB Read-Model через <c>[LoggerMessage]</c> (0 боксинга).
/// </summary>
internal static partial class InventoryMongoLog
{
    [LoggerMessage(
        EventId = 6301,
        Level = LogLevel.Debug,
        Message = "Skipped stale MongoDB {Collection} projection for {Key} (incoming version {Version})")]
    internal static partial void StaleProjectionSkipped(ILogger logger, string collection, string key, long version);

    [LoggerMessage(
        EventId = 6302,
        Level = LogLevel.Information,
        Message = "Ensured MongoDB Read-Model indexes on database {DatabaseName} ({StockCollection}, {ReservationCollection})")]
    internal static partial void IndexesEnsured(
        ILogger logger,
        string databaseName,
        string stockCollection,
        string reservationCollection);
}
