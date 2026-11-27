using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace ProductsFlow.Support.Application.Decorators;

/// <summary>
/// Метрики прикладного CQRS-конвейера Support на базе <see cref="Meter"/> и стекового <see cref="TagList"/>
/// со строго низкокардинальными тегами (<c>handler</c>, <c>kind</c>, <c>outcome</c>, <c>error_type</c>).
/// </summary>
public sealed class SupportApplicationMetrics : IDisposable
{
    /// <summary>
    /// Имя <see cref="Meter"/> для подключения в OpenTelemetry / Prometheus.
    /// </summary>
    public const string MeterName = "ProductsFlow.Support.Application";

    private readonly Meter meter;
    private readonly Counter<long> requests;
    private readonly Histogram<double> durationMs;

    /// <summary>
    /// Инициализирует инструменты счётчика запросов и гистограммы длительности CQRS-обработчиков Support.
    /// </summary>
    public SupportApplicationMetrics()
    {
        this.meter = new Meter(MeterName, "1.0.0");
        this.requests = this.meter.CreateCounter<long>(
            name: "support.cqrs.requests",
            unit: "{request}",
            description: "Количество выполненных команд и запросов Support CQRS по исходам.");
        this.durationMs = this.meter.CreateHistogram<double>(
            name: "support.cqrs.duration_ms",
            unit: "ms",
            description: "Длительность выполнения команд и запросов Support CQRS в миллисекундах.");
    }

    /// <summary>
    /// Фиксирует завершение команды или запроса.
    /// </summary>
    /// <param name="handler">Имя команды или запроса.</param>
    /// <param name="kind">Вид операции (<c>command</c> или <c>query</c>).</param>
    /// <param name="outcome">Исход (<c>success</c>, <c>failure</c>, <c>cancelled</c>, <c>exception</c>).</param>
    /// <param name="errorType">Категория ошибки (<c>none</c>, <c>Validation</c>, <c>NotFound</c>, <c>Conflict</c>, <c>Forbidden</c>).</param>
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

        this.requests.Add(1, tags);
        this.durationMs.Record(elapsedMs, tags);
    }

    /// <inheritdoc />
    public void Dispose() => this.meter.Dispose();
}
