using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace ProductsFlow.Inventory.Application.Decorators;

/// <summary>
/// Метрики прикладного CQRS-конвейера Inventory на базе <see cref="Meter"/> и стекового <see cref="TagList"/>
/// со строго низкокардинальными тегами (<c>handler</c>, <c>kind</c>, <c>outcome</c>, <c>error_type</c>).
/// </summary>
public sealed class InventoryApplicationMetrics : IDisposable
{
    /// <summary>
    /// Имя <see cref="Meter"/> для подключения в OpenTelemetry / Prometheus.
    /// </summary>
    public const string MeterName = "ProductsFlow.Inventory.Application";

    private readonly Meter meter;
    private readonly Counter<long> requests;
    private readonly Histogram<double> durationMs;

    /// <summary>
    /// Инициализирует инструменты счётчика запросов и гистограммы длительности CQRS-обработчиков Inventory.
    /// </summary>
    public InventoryApplicationMetrics()
    {
        meter = new Meter(MeterName, "1.0.0");
        requests = meter.CreateCounter<long>(
            name: "inventory.cqrs.requests",
            unit: "{request}",
            description: "Количество выполненных команд и запросов Inventory CQRS по исходам.");
        durationMs = meter.CreateHistogram<double>(
            name: "inventory.cqrs.duration_ms",
            unit: "ms",
            description: "Длительность выполнения команд и запросов Inventory CQRS в миллисекундах.");
    }

    /// <summary>
    /// Фиксирует завершение команды или запроса.
    /// </summary>
    /// <param name="handler">Имя команды или запроса.</param>
    /// <param name="kind">Вид операции (<c>command</c> или <c>query</c>).</param>
    /// <param name="outcome">Исход (<c>success</c>, <c>failure</c>, <c>cancelled</c>, <c>exception</c>).</param>
    /// <param name="errorType">Категория ошибки (<c>none</c>, <c>Validation</c>, <c>NotFound</c>, <c>Conflict</c>).</param>
    /// <param name="elapsedMs">Длительность в миллисекундах.</param>
    public void Record(string handler, string kind, string outcome, string errorType, double elapsedMs)
    {
        var tags = new TagList
        {
            { "handler", handler },
            { "kind", kind },
            { "outcome", outcome },
            { "error_type", errorType }
        };

        requests.Add(1, tags);
        durationMs.Record(elapsedMs, tags);
    }

    /// <inheritdoc />
    public void Dispose() => meter.Dispose();
}
