using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace ProductsFlow.Catalog.Application.Decorators;

/// <summary>
/// Метрики прикладного CQRS-конвейера на базе <see cref="Meter"/> (<c>System.Diagnostics.Metrics</c>).
/// Использует только теги с низкой кардинальностью (<c>handler</c>, <c>kind</c>, <c>outcome</c>, <c>error_type</c>)
/// и значимую структуру <see cref="TagList"/> на стеке (0 аллокаций массива тегов).
/// </summary>
public sealed class CatalogApplicationMetrics : IDisposable
{
    /// <summary>
    /// Имя <see cref="Meter"/> для подключения в OpenTelemetry / Prometheus.
    /// </summary>
    public const string MeterName = "ProductsFlow.Catalog.Application";

    private readonly Meter meter;
    private readonly Counter<long> requests;
    private readonly Histogram<double> durationMs;

    /// <summary>
    /// Инициализирует инструменты счётчика вызовов и гистограммы длительности CQRS-обработчиков.
    /// </summary>
    public CatalogApplicationMetrics()
    {
        this.meter = new Meter(MeterName, "1.0.0");
        this.requests = this.meter.CreateCounter<long>(
            name: "catalog.cqrs.requests",
            unit: "{request}",
            description: "Количество выполненных команд и запросов Catalog CQRS по исходам.");
        this.durationMs = this.meter.CreateHistogram<double>(
            name: "catalog.cqrs.duration_ms",
            unit: "ms",
            description: "Длительность выполнения команд и запросов Catalog CQRS в миллисекундах.");
    }

    /// <summary>
    /// Фиксирует завершение команды или запроса с безопасными низкокардинальными тегами.
    /// </summary>
    /// <param name="handler">Имя команды или запроса.</param>
    /// <param name="kind">Вид операции (<c>command</c> или <c>query</c>).</param>
    /// <param name="outcome">Исход выполнения (<c>success</c>, <c>failure</c>, <c>cancelled</c>, <c>exception</c>).</param>
    /// <param name="errorType">Категория ошибки (<c>none</c>, <c>Validation</c>, <c>NotFound</c>, <c>Conflict</c> и т.д.).</param>
    /// <param name="elapsedMs">Длительность выполнения в миллисекундах.</param>
    public void Record(string handler, string kind, string outcome, string errorType, double elapsedMs)
    {
        var tags = new TagList
        {
            { "handler", handler },
            { "kind", kind },
            { "outcome", outcome },
            { "error_type", errorType }
        };

        this.requests.Add(1, tags);
        this.durationMs.Record(elapsedMs, tags);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        this.meter.Dispose();
    }
}
