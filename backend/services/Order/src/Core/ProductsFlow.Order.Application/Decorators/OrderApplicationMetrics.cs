using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace ProductsFlow.Order.Application.Decorators;

/// <summary>
/// Метрики прикладного CQRS-конвейера Order на базе <see cref="Meter"/> (<c>System.Diagnostics.Metrics</c>).
/// Использует только низкокардинальные теги (<c>handler</c>, <c>kind</c>, <c>outcome</c>, <c>error_type</c>)
/// и структуру <see cref="TagList"/> на стеке (0 аллокаций массива тегов).
/// </summary>
public sealed class OrderApplicationMetrics : IDisposable
{
    /// <summary>
    /// Имя <see cref="Meter"/> для подключения в OpenTelemetry / Prometheus.
    /// </summary>
    public const string MeterName = "ProductsFlow.Order.Application";

    private readonly Meter meter;
    private readonly Counter<long> requests;
    private readonly Histogram<double> durationMs;

    /// <summary>
    /// Инициализирует инструменты счётчика запросов и гистограммы длительности CQRS-обработчиков Order.
    /// </summary>
    public OrderApplicationMetrics()
    {
        meter = new Meter(MeterName, "1.0.0");
        requests = meter.CreateCounter<long>(
            name: "order.cqrs.requests",
            unit: "{request}",
            description: "Количество выполненных команд и запросов Order CQRS по исходам.");
        durationMs = meter.CreateHistogram<double>(
            name: "order.cqrs.duration_ms",
            unit: "ms",
            description: "Длительность выполнения команд и запросов Order CQRS в миллисекундах.");
    }

    /// <summary>
    /// Фиксирует завершение команды или запроса с низкокардинальными тегами.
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

        requests.Add(1, tags);
        durationMs.Record(elapsedMs, tags);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        meter.Dispose();
    }
}
