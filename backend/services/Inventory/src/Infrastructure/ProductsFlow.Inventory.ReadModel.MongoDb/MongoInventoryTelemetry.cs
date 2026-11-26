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

    /// <summary>
    /// Инициализирует счётчики операций и пропущенных устаревших событий MongoDB Read-Model.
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
    }

    /// <summary>
    /// Фиксирует операцию над коллекцией MongoDB.
    /// </summary>
    /// <param name="collection">Логическое имя коллекции (<c>stock</c> или <c>reservation</c>).</param>
    /// <param name="operation">Операция (<c>get</c>, <c>upsert</c>, <c>indexes</c>).</param>
    /// <param name="outcome">Исход (<c>success</c>, <c>stale_skipped</c>, <c>failure</c>).</param>
    public void RecordOperation(string collection, string operation, string outcome)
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
