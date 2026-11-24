using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace ProductsFlow.Catalog.Search;

/// <summary>
/// Метрики поискового слоя Catalog (<c>OpenSearch</c> + <c>Redis</c> кэш первой страницы)
/// на базе <see cref="Meter"/> и стекового <see cref="TagList"/> со строго низкокардинальными тегами.
/// </summary>
public sealed class CatalogSearchMetrics : IDisposable
{
    /// <summary>
    /// Имя <see cref="Meter"/> для подключения в OpenTelemetry / Prometheus.
    /// </summary>
    public const string MeterName = "ProductsFlow.Catalog.Search";

    private readonly Meter meter;
    private readonly Counter<long> cacheRequests;
    private readonly Histogram<double> openSearchDurationMs;

    /// <summary>
    /// Инициализирует инструменты счётчика кэша и гистограммы длительности запросов OpenSearch.
    /// </summary>
    public CatalogSearchMetrics()
    {
        this.meter = new Meter(MeterName, "1.0.0");
        this.cacheRequests = this.meter.CreateCounter<long>(
            name: "catalog.search.cache.requests",
            unit: "{request}",
            description: "Исходы обращений к Redis-кэшу первой страницы поиска (hit/miss/bypass/error).");
        this.openSearchDurationMs = this.meter.CreateHistogram<double>(
            name: "catalog.opensearch.duration_ms",
            unit: "ms",
            description: "Длительность операций OpenSearch в миллисекундах.");
    }

    /// <summary>
    /// Фиксирует исход обращения к кэшу поиска (<c>hit</c>, <c>miss</c>, <c>bypass</c>, <c>error</c>).
    /// </summary>
    /// <param name="result">Низкокардинальный код исхода.</param>
    public void RecordCache(string result)
    {
        var tags = new TagList { { "result", result } };
        this.cacheRequests.Add(1, tags);
    }

    /// <summary>
    /// Фиксирует длительность операции OpenSearch.
    /// </summary>
    /// <param name="operation">Тип операции (<c>search</c>, <c>index</c>, <c>delete</c>, <c>update_owner</c>, <c>reindex</c>).</param>
    /// <param name="outcome">Исход (<c>ok</c> или <c>error</c>).</param>
    /// <param name="elapsedMs">Длительность в миллисекундах.</param>
    public void RecordOpenSearch(string operation, string outcome, double elapsedMs)
    {
        var tags = new TagList
        {
            { "operation", operation },
            { "outcome", outcome }
        };
        this.openSearchDurationMs.Record(elapsedMs, tags);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        this.meter.Dispose();
    }
}
