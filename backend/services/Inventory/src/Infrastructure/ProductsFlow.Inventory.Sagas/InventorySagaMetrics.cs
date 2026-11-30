using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace ProductsFlow.Inventory.Sagas;

/// <summary>
/// Метрики транспортного контура MassTransit-команд саги и фонового TTL-освобождения резервов Inventory.
/// </summary>
public sealed class InventorySagaMetrics : IDisposable
{
    /// <summary>
    /// Каноническое имя <see cref="Meter"/> для подключения в OpenTelemetry / Prometheus.
    /// </summary>
    public const string MeterName = "ProductsFlow.Inventory.Sagas";

    private readonly Meter meter;
    private readonly Counter<long> commandsCounter;
    private readonly Histogram<double> commandDurationMs;
    private readonly Histogram<int> commandLinesHistogram;
    private readonly Counter<long> ttlExpiredReservations;
    private readonly Counter<long> ttlReleasedLines;

    /// <summary>
    /// Инициализирует счётчики и гистограммы команд саги и TTL-sweep Inventory.
    /// </summary>
    public InventorySagaMetrics()
    {
        meter = new Meter(MeterName, "1.0.0");
        commandsCounter = meter.CreateCounter<long>(
            name: "inventory.saga.commands",
            unit: "{command}",
            description: "Количество обработанных команд саги Order в Inventory (reserve/allocate/release).");
        commandDurationMs = meter.CreateHistogram<double>(
            name: "inventory.saga.command_duration_ms",
            unit: "ms",
            description: "Длительность транзакционной обработки команды саги Order в Inventory.");
        commandLinesHistogram = meter.CreateHistogram<int>(
            name: "inventory.saga.command_lines",
            unit: "{line}",
            description: "Количество товарных позиций в одной команде резервирования.");
        ttlExpiredReservations = meter.CreateCounter<long>(
            name: "inventory.ttl_sweep.expired_reservations",
            unit: "{reservation}",
            description: "Количество просроченных активных резервов, освобождённых фоновым TTL-sweep.");
        ttlReleasedLines = meter.CreateCounter<long>(
            name: "inventory.ttl_sweep.released_lines",
            unit: "{line}",
            description: "Количество товарных строк, возвращённых в доступный остаток при TTL-sweep.");
    }

    /// <summary>
    /// Фиксирует завершение обработки команды саги.
    /// </summary>
    /// <param name="kind">Вид команды (<c>reserve</c>, <c>allocate</c>, <c>release</c>).</param>
    /// <param name="outcome">Исход (<c>success</c>, <c>partial</c>, <c>skipped</c>, <c>failure</c>).</param>
    /// <param name="durationMilliseconds">Длительность выполнения команды в миллисекундах.</param>
    /// <param name="lineCount">Опциональное число товарных строк команды.</param>
    public void RecordCommand(string kind, string outcome, double durationMilliseconds, int? lineCount = null)
    {
        var tags = new TagList
        {
            { "kind", kind },
            { "outcome", outcome }
        };

        commandsCounter.Add(1, tags);
        commandDurationMs.Record(Math.Max(0, durationMilliseconds), tags);

        if (lineCount.HasValue)
        {
            commandLinesHistogram.Record(Math.Max(0, lineCount.Value), tags);
        }
    }

    /// <summary>
    /// Фиксирует результаты цикла фонового TTL-освобождения просроченных резервов.
    /// </summary>
    /// <param name="expiredReservations">Число освобождённых резервов.</param>
    /// <param name="releasedLines">Число освобождённых позиций.</param>
    public void RecordTtlSweep(int expiredReservations, int releasedLines)
    {
        if (expiredReservations > 0)
        {
            ttlExpiredReservations.Add(expiredReservations);
        }

        if (releasedLines > 0)
        {
            ttlReleasedLines.Add(releasedLines);
        }
    }

    /// <inheritdoc />
    public void Dispose() => meter.Dispose();
}
