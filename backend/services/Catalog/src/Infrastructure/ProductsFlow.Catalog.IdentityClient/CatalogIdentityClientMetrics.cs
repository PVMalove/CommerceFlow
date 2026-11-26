using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace ProductsFlow.Catalog.IdentityClient;

/// <summary>
/// Метрики HTTP-клиента <c>Identity</c> на базе <see cref="Meter"/> с низкой кардинальностью тегов
/// (<c>outcome = ok | denied | unavailable | cancelled</c>, без утечек токенов и идентификаторов пользователей).
/// </summary>
public sealed class CatalogIdentityClientMetrics : IDisposable
{
    /// <summary>
    /// Имя источника метрик OpenTelemetry/Prometheus для Identity-клиента Catalog.
    /// </summary>
    public const string MeterName = "ProductsFlow.Catalog.IdentityClient";

    private readonly Meter meter;
    private readonly Counter<long> requests;
    private readonly Histogram<double> durationMs;

    /// <summary>
    /// Инициализирует счётчик обращений и гистограмму длительности вызовов <c>Identity</c>.
    /// </summary>
    public CatalogIdentityClientMetrics()
    {
        this.meter = new Meter(MeterName, "1.0.0");
        this.requests = this.meter.CreateCounter<long>(
            "catalog.identity.requests",
            unit: "{requests}",
            description:
            "Количество обращений Catalog к сервису Identity по исходу (ok/denied/unavailable/cancelled).");
        this.durationMs = this.meter.CreateHistogram<double>(
            "catalog.identity.duration_ms",
            unit: "ms",
            description: "Длительность проверки токена пользователя в сервисе Identity.");
    }

    /// <summary>
    /// Фиксирует исход и время обращения к Identity без аллокации массива тегов (через стековый <see cref="TagList"/>).
    /// </summary>
    /// <param name="outcome">Низкокардинальный исход: <c>ok</c>, <c>denied</c>, <c>unavailable</c> или <c>cancelled</c>.</param>
    /// <param name="elapsedMs">Длительность операции в миллисекундах.</param>
    public void Record(string outcome, double elapsedMs)
    {
        var tags = new TagList
        {
            { "outcome", outcome }
        };
        this.requests.Add(1, in tags);
        this.durationMs.Record(elapsedMs, in tags);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        this.meter.Dispose();
    }
}
