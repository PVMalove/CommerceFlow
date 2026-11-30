using System.Collections.Concurrent;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using ProductsFlow.Catalog.Application.Errors;

namespace ProductsFlow.Catalog.ReadModel.Postgres.Routing;

/// <summary>
/// Результат маршрутизации чтения PostgreSQL Read-Model (целевой шард, долгоживущий пул и признак fallback на primary).
/// </summary>
/// <param name="ShardId">Идентификатор выбранного шарда.</param>
/// <param name="DataSource">Долгоживущий пул <see cref="NpgsqlDataSource"/>.</param>
/// <param name="Target">Целевой узел (<c>primary</c>, <c>replica</c> или <c>fallback</c>).</param>
/// <param name="IsFallbackToPrimary"><c>true</c>, если чтение переведено на primary из-за отставания или недоступности реплики.</param>
public readonly record struct ReadModelRouteResolution(
    string ShardId,
    NpgsqlDataSource DataSource,
    string Target,
    bool IsFallbackToPrimary);

/// <summary>
/// Контракт маршрутизатора PostgreSQL Read-Model: разделение подключений primary/replica,
/// контроль свежести реплики, ограниченная квота fallback на primary и версионированное шардирование <c>tenant_id → shard_id</c>.
/// </summary>
public interface ICatalogReadModelShardRouter
{
    /// <summary>Актуальная версия реестра маршрутизации шардов.</summary>
    int RegistryVersion { get; }

    /// <summary>Признак наличия хотя бы одной настроенной read-реплики.</summary>
    bool HasAnyReadReplicas { get; }

    /// <summary>
    /// Разрешает целевой endpoint для публичного чтения (<c>replica</c> при подтверждённой свежести либо <c>primary</c>/<c>fallback</c>).
    /// При включённом шардировании и неизвестном <paramref name="tenantId"/> бросает <see cref="CatalogShardNotAssignedException"/>.
    /// </summary>
    /// <param name="tenantId">Идентификатор tenant (или <c>null</c> для legacy-маршрута).</param>
    /// <returns>Маршрут чтения с долгоживущим пулом подключений.</returns>
    ReadModelRouteResolution ResolveReadEndpoint(Guid? tenantId);

    /// <summary>
    /// Разрешает primary endpoint шарда для записи проекций и дедупликации.
    /// </summary>
    /// <param name="tenantId">Идентификатор tenant (или <c>null</c> для legacy-маршрута).</param>
    /// <returns>Пара <c>(ShardId, PrimaryDataSource)</c>.</returns>
    (string ShardId, NpgsqlDataSource Primary) ResolveWriteEndpoint(Guid? tenantId);

    /// <summary>
    /// Возвращает все активные primary-шарды (для доставки глобальных событий Identity и прогона DDL-миграций).
    /// </summary>
    /// <returns>Список всех активных шардов.</returns>
    IReadOnlyList<(string ShardId, NpgsqlDataSource Primary)> GetAllPrimaryShards();

    /// <summary>
    /// Выполняет операцию чтения с применением квоты fallback на primary, если <paramref name="route"/> указывает на fallback.
    /// </summary>
    /// <typeparam name="T">Тип результата чтения.</typeparam>
    /// <param name="route">Разрешённый маршрут чтения.</param>
    /// <param name="action">Операция чтения из выбранного <see cref="NpgsqlDataSource"/>.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Результат чтения.</returns>
    Task<T> ExecuteReadAsync<T>(
        ReadModelRouteResolution route,
        Func<NpgsqlDataSource, CancellationToken, Task<T>> action,
        CancellationToken cancellationToken);

    /// <summary>
    /// Обновляет наблюдаемое состояние свежести read-реплики шарда (используется монитором и тестами).
    /// </summary>
    /// <param name="shardId">Идентификатор шарда.</param>
    /// <param name="isHealthy">Доступна ли реплика.</param>
    /// <param name="lagSeconds">Измеренное отставание репликации в секундах.</param>
    void UpdateReplicaFreshness(string shardId, bool isHealthy, double lagSeconds);

    /// <summary>
    /// Опрашивает все настроенные read-реплики и обновляет их состояние свежести и метрики отставания.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Задача завершения опроса.</returns>
    Task ProbeAllReplicasAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Реализация <see cref="ICatalogReadModelShardRouter"/> с долгоживущими пулами <see cref="NpgsqlDataSource"/>
/// на каждый endpoint, контролем лага репликации и ограниченной квотой fallback на primary.
/// </summary>
public sealed class CatalogReadModelShardRouter : ICatalogReadModelShardRouter, IAsyncDisposable, IDisposable
{
    private const string DefaultShardId = "default";

    private const string ReplicaLagProbeSql = """
                                              SELECT CASE
                                                  WHEN pg_is_in_recovery()
                                                      THEN COALESCE(EXTRACT(EPOCH FROM (now() - pg_last_xact_replay_timestamp())), 0)::double precision
                                                  ELSE 0::double precision
                                              END;
                                              """;

    private readonly CatalogReadModelPostgresOptions options;
    private readonly CatalogReadModelMetrics metrics;
    private readonly ILogger<CatalogReadModelShardRouter> logger;
    private readonly Dictionary<string, ShardPools> shards = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ReplicaFreshness> replicaStates = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim primaryFallbackQuota;

    /// <summary>
    /// Инициализирует долгоживущие пулы подключений для одношардовой либо многошардовой конфигурации Read-Model.
    /// </summary>
    /// <param name="optionsMonitor">Параметры подключений, свежести реплик и шардирования.</param>
    /// <param name="metrics">Метрики маршрутизации и лага реплик.</param>
    /// <param name="logger">Журнал состояния реплик (без строк подключения).</param>
    /// <param name="defaultPrimaryDataSource">Опциональный предсозданный primary-пул для одношардового режима.</param>
    public CatalogReadModelShardRouter(
        IOptionsMonitor<CatalogReadModelPostgresOptions> optionsMonitor,
        CatalogReadModelMetrics metrics,
        ILogger<CatalogReadModelShardRouter> logger,
        NpgsqlDataSource? defaultPrimaryDataSource = null)
    {
        ArgumentNullException.ThrowIfNull(optionsMonitor);
        ArgumentNullException.ThrowIfNull(metrics);
        ArgumentNullException.ThrowIfNull(logger);

        this.options = optionsMonitor.CurrentValue;
        this.metrics = metrics;
        this.logger = logger;
        this.primaryFallbackQuota = new SemaphoreSlim(
            this.options.MaxPrimaryFallbackConcurrency,
            this.options.MaxPrimaryFallbackConcurrency);

        if (this.options.Sharding.Enabled)
        {
            if (this.options.Sharding.Shards.Count == 0)
            {
                throw new InvalidOperationException("CatalogReadModelPostgres:Sharding:Shards must contain at least one shard when sharding is enabled.");
            }

            foreach (var (shardId, endpoint) in this.options.Sharding.Shards)
            {
                var maxPool = endpoint.MaxPoolSize ?? this.options.MaxPoolSize;
                var primary = BuildDataSource(endpoint.PrimaryConnectionString, maxPool);
                NpgsqlDataSource? replica = string.IsNullOrWhiteSpace(endpoint.ReadReplicaConnectionString)
                    ? null
                    : BuildDataSource(endpoint.ReadReplicaConnectionString, maxPool);
                this.shards[shardId] = new ShardPools(shardId, primary, replica, OwnsPrimary: true);
                if (replica is not null)
                {
                    this.replicaStates[shardId] = new ReplicaFreshness(IsHealthy: true, LagSeconds: 0d);
                }
            }
        }
        else
        {
            var primary = defaultPrimaryDataSource ?? BuildDataSource(this.options.ConnectionString, this.options.MaxPoolSize);
            NpgsqlDataSource? replica = string.IsNullOrWhiteSpace(this.options.ReadReplicaConnectionString)
                ? null
                : BuildDataSource(this.options.ReadReplicaConnectionString, this.options.MaxPoolSize);
            this.shards[DefaultShardId] = new ShardPools(DefaultShardId, primary, replica, OwnsPrimary: defaultPrimaryDataSource is null);
            if (replica is not null)
            {
                this.replicaStates[DefaultShardId] = new ReplicaFreshness(IsHealthy: true, LagSeconds: 0d);
            }
        }
    }

    /// <inheritdoc />
    public int RegistryVersion => this.options.Sharding.RegistryVersion;

    /// <inheritdoc />
    public bool HasAnyReadReplicas => this.replicaStates.Count > 0;

    /// <inheritdoc />
    public ReadModelRouteResolution ResolveReadEndpoint(Guid? tenantId)
    {
        var pools = ResolveShardPools(tenantId);
        if (pools.Replica is null)
        {
            this.metrics.RecordRoute("primary", pools.ShardId);
            return new ReadModelRouteResolution(pools.ShardId, pools.Primary, "primary", IsFallbackToPrimary: false);
        }

        if (this.replicaStates.TryGetValue(pools.ShardId, out var state)
            && state.IsHealthy
            && state.LagSeconds <= this.options.MaxReplicaLagSeconds)
        {
            this.metrics.RecordRoute("replica", pools.ShardId);
            return new ReadModelRouteResolution(pools.ShardId, pools.Replica, "replica", IsFallbackToPrimary: false);
        }

        this.metrics.RecordRoute("fallback", pools.ShardId);
        return new ReadModelRouteResolution(pools.ShardId, pools.Primary, "fallback", IsFallbackToPrimary: true);
    }

    /// <inheritdoc />
    public (string ShardId, NpgsqlDataSource Primary) ResolveWriteEndpoint(Guid? tenantId)
    {
        var pools = ResolveShardPools(tenantId);
        return (pools.ShardId, pools.Primary);
    }

    /// <inheritdoc />
    public IReadOnlyList<(string ShardId, NpgsqlDataSource Primary)> GetAllPrimaryShards()
    {
        var result = new List<(string ShardId, NpgsqlDataSource Primary)>(this.shards.Count);
        foreach (var pools in this.shards.Values)
        {
            result.Add((pools.ShardId, pools.Primary));
        }

        return result;
    }

    /// <inheritdoc />
    public async Task<T> ExecuteReadAsync<T>(
        ReadModelRouteResolution route,
        Func<NpgsqlDataSource, CancellationToken, Task<T>> action,
        CancellationToken cancellationToken)
    {
        if (!route.IsFallbackToPrimary)
        {
            return await action(route.DataSource, cancellationToken);
        }

        var wait = TimeSpan.FromMilliseconds(this.options.PrimaryFallbackWaitTimeoutMs);
        if (!await this.primaryFallbackQuota.WaitAsync(wait, cancellationToken))
        {
            this.metrics.RecordRoute("rejected", route.ShardId);
            throw new CatalogCapacityExceededException("postgres_primary_fallback");
        }

        try
        {
            return await action(route.DataSource, cancellationToken);
        }
        finally
        {
            this.primaryFallbackQuota.Release();
        }
    }

    /// <inheritdoc />
    public void UpdateReplicaFreshness(string shardId, bool isHealthy, double lagSeconds)
    {
        var normalizedLag = Math.Max(0d, lagSeconds);
        this.replicaStates[shardId] = new ReplicaFreshness(isHealthy, normalizedLag);
        this.metrics.RecordReplicaLag(shardId, normalizedLag);
    }

    /// <inheritdoc />
    public async Task ProbeAllReplicasAsync(CancellationToken cancellationToken = default)
    {
        foreach (var pools in this.shards.Values)
        {
            if (pools.Replica is null)
            {
                continue;
            }

            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                await using var command = pools.Replica.CreateCommand(ReplicaLagProbeSql);
                command.CommandTimeout = 2;
                var scalar = await command.ExecuteScalarAsync(timeout.Token);
                var lagSeconds = scalar is double d ? d : Convert.ToDouble(scalar);
                UpdateReplicaFreshness(pools.ShardId, isHealthy: true, lagSeconds);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                UpdateReplicaFreshness(pools.ShardId, isHealthy: false, lagSeconds: this.options.MaxReplicaLagSeconds + 1d);
                this.logger.LogWarning(exception, "Read-replica freshness probe failed for Catalog Read-Model shard '{ShardId}'.", pools.ShardId);
            }
        }
    }

    private ShardPools ResolveShardPools(Guid? tenantId)
    {
        if (!this.options.Sharding.Enabled)
        {
            return this.shards[DefaultShardId];
        }

        string shardId;
        if (!tenantId.HasValue)
        {
            shardId = this.options.Sharding.LegacyShardId;
        }
        else if (!this.options.Sharding.TenantAssignments.TryGetValue(tenantId.Value, out var assigned))
        {
            throw new CatalogShardNotAssignedException(tenantId.Value, this.options.Sharding.RegistryVersion);
        }
        else
        {
            shardId = assigned;
        }

        if (!this.shards.TryGetValue(shardId, out var pools))
        {
            throw new CatalogShardNotAssignedException(tenantId ?? Guid.Empty, this.options.Sharding.RegistryVersion);
        }

        return pools;
    }

    private static NpgsqlDataSource BuildDataSource(string connectionString, int maxPoolSize)
    {
        var csBuilder = new NpgsqlConnectionStringBuilder(connectionString);
        if (csBuilder.MaxPoolSize == 100 || csBuilder.MaxPoolSize > maxPoolSize)
        {
            csBuilder.MaxPoolSize = maxPoolSize;
        }

        return new NpgsqlDataSourceBuilder(csBuilder.ConnectionString).Build();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        this.primaryFallbackQuota.Dispose();
        foreach (var pools in this.shards.Values)
        {
            if (pools.OwnsPrimary)
            {
                pools.Primary.Dispose();
            }

            pools.Replica?.Dispose();
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        this.primaryFallbackQuota.Dispose();
        foreach (var pools in this.shards.Values)
        {
            if (pools.OwnsPrimary)
            {
                await pools.Primary.DisposeAsync();
            }

            if (pools.Replica is not null)
            {
                await pools.Replica.DisposeAsync();
            }
        }
    }

    private sealed record ShardPools(string ShardId, NpgsqlDataSource Primary, NpgsqlDataSource? Replica, bool OwnsPrimary);

    private readonly record struct ReplicaFreshness(bool IsHealthy, double LagSeconds);
}

/// <summary>
/// Фоновый монитор свежести read-реплик PostgreSQL Read-Model; автоматически исключает отставшие
/// или недоступные реплики из маршрутизации публичного чтения.
/// </summary>
public sealed class ReplicaFreshnessMonitorService(
    ICatalogReadModelShardRouter router,
    IOptionsMonitor<CatalogReadModelPostgresOptions> optionsMonitor) : BackgroundService
{
    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!router.HasAnyReadReplicas)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            await router.ProbeAllReplicasAsync(stoppingToken);
            var interval = TimeSpan.FromSeconds(Math.Max(1, optionsMonitor.CurrentValue.ReplicaProbeIntervalSeconds));
            await Task.Delay(interval, stoppingToken);
        }
    }
}
