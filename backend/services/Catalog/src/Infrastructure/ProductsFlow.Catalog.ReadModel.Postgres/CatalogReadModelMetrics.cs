using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace ProductsFlow.Catalog.ReadModel.Postgres;

/// <summary>
/// Метрики Dapper / прямых Npgsql-операций PostgreSQL Read-Model (длительность, маршрутизация primary/replica/fallback,
/// лаг репликации и ошибки) со строго низкокардинальными тегами (без SQL-параметров и payload).
/// </summary>
public sealed class CatalogReadModelMetrics : IDisposable
{
    /// <summary>
    /// Имя <see cref="Meter"/> для подключения в OpenTelemetry / Prometheus.
    /// </summary>
    public const string MeterName = "ProductsFlow.Catalog.ReadModel.Postgres";

    private readonly Meter meter;
    private readonly Histogram<double> queryDurationMs;
    private readonly Counter<long> routeRequests;
    private readonly Counter<long> cacheRequests;
    private readonly Histogram<double> replicaLagSeconds;

    /// <summary>
    /// Инициализирует счётчики и гистограммы PostgreSQL Read-Model.
    /// </summary>
    public CatalogReadModelMetrics()
    {
        this.meter = new Meter(MeterName, "1.0.0");
        this.queryDurationMs = this.meter.CreateHistogram<double>(
            name: "catalog.readmodel.query.duration_ms",
            unit: "ms",
            description: "Длительность Dapper/Npgsql операций PostgreSQL Read-Model в миллисекундах.");
        this.routeRequests = this.meter.CreateCounter<long>(
            name: "catalog.readmodel.route.requests",
            unit: "{request}",
            description: "Маршрутизация чтений Read-Model по целям (primary/replica/fallback/rejected).");
        this.cacheRequests = this.meter.CreateCounter<long>(
            name: "catalog.readmodel.cache.requests",
            unit: "{request}",
            description: "Исходы обращений к Redis-кэшу карточек и первой страницы витрины (hit/miss/bypass/error/coalesced/rejected).");
        this.replicaLagSeconds = this.meter.CreateHistogram<double>(
            name: "catalog.readmodel.replica_lag.seconds",
            unit: "s",
            description: "Измеренное отставание read-реплики PostgreSQL Read-Model в секундах.");
    }

    /// <summary>
    /// Фиксирует длительность и исход Dapper/Npgsql операции Read-Model.
    /// </summary>
    /// <param name="operation">Низкокардинальное имя операции (<c>get_by_id</c>, <c>list</c>, <c>upsert_snapshot</c> и т.д.).</param>
    /// <param name="target">Целевой узел (<c>primary</c>, <c>replica</c>, <c>fallback</c>).</param>
    /// <param name="shardId">Идентификатор шарда (например <c>default</c>, <c>shard-1</c>).</param>
    /// <param name="outcome">Исход (<c>ok</c> или <c>error</c>).</param>
    /// <param name="elapsedMs">Длительность в миллисекундах.</param>
    public void RecordQuery(string operation, string target, string shardId, string outcome, double elapsedMs)
    {
        var tags = new TagList
        {
            { "operation", operation },
            { "target", target },
            { "shard", shardId },
            { "outcome", outcome }
        };
        this.queryDurationMs.Record(elapsedMs, tags);
    }

    /// <summary>
    /// Фиксирует выбранный маршрут чтения (<c>primary</c>, <c>replica</c>, <c>fallback</c>, <c>rejected</c>).
    /// </summary>
    /// <param name="target">Цель маршрутизации.</param>
    /// <param name="shardId">Идентификатор шарда.</param>
    public void RecordRoute(string target, string shardId)
    {
        var tags = new TagList
        {
            { "target", target },
            { "shard", shardId }
        };
        this.routeRequests.Add(1, tags);
    }

    /// <summary>
    /// Фиксирует исход обращения к распределённому кэшу витрины/карточки.
    /// </summary>
    /// <param name="entity">Тип сущности (<c>card</c> или <c>list</c>).</param>
    /// <param name="result">Низкокардинальный исход (<c>hit</c>, <c>miss</c>, <c>bypass</c>, <c>error</c>, <c>coalesced</c>, <c>rejected</c>).</param>
    public void RecordCache(string entity, string result)
    {
        var tags = new TagList
        {
            { "entity", entity },
            { "result", result }
        };
        this.cacheRequests.Add(1, tags);
    }

    /// <summary>
    /// Фиксирует измеренное отставание реплики PostgreSQL.
    /// </summary>
    /// <param name="shardId">Идентификатор шарда.</param>
    /// <param name="lagSeconds">Отставание в секундах.</param>
    public void RecordReplicaLag(string shardId, double lagSeconds)
    {
        var tags = new TagList { { "shard", shardId } };
        this.replicaLagSeconds.Record(Math.Max(0d, lagSeconds), tags);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        this.meter.Dispose();
    }
}
