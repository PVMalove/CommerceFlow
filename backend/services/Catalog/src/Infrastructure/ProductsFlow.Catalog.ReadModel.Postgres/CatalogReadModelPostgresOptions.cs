using System.ComponentModel.DataAnnotations;

namespace ProductsFlow.Catalog.ReadModel.Postgres;

/// <summary>
/// Параметры подключения к выделенной кросс-сервисной PostgreSQL Read-Model БД:
/// раздельные пулы primary и read-replica, контроль свежести реплики, квота fallback на primary
/// и опциональный версионированный реестр шардирования <c>tenant_id → shard_id</c>.
/// </summary>
public sealed class CatalogReadModelPostgresOptions
{
    /// <summary>
    /// Имя секции конфигурации по умолчанию.
    /// </summary>
    public const string SectionName = "CatalogReadModelPostgres";

    /// <summary>
    /// Строка подключения к primary PostgreSQL Read-Model БД (используется в одношардовом режиме); не подлежит логированию.
    /// </summary>
    [Required]
    public string ConnectionString { get; set; } = string.Empty;

    /// <summary>
    /// Опциональная строка подключения к read-реплике PostgreSQL для публичного чтения (при подтверждённой свежести).
    /// </summary>
    public string? ReadReplicaConnectionString { get; set; }

    /// <summary>
    /// Таймаут SQL-команд чтения и проекции в секундах.
    /// </summary>
    [Range(1, 120)]
    public int CommandTimeoutSeconds { get; set; } = 15;

    /// <summary>
    /// Максимальный размер пула подключений на каждый целевой endpoint (<c>primary</c>/<c>replica</c>) одного пода.
    /// </summary>
    [Range(1, 500)]
    public int MaxPoolSize { get; set; } = 30;

    /// <summary>
    /// Предельно допустимое отставание read-реплики в секундах; при превышении реплика исключается из маршрутизации.
    /// </summary>
    [Range(0.1, 300.0)]
    public double MaxReplicaLagSeconds { get; set; } = 5.0;

    /// <summary>
    /// Интервал фоновой проверки свежести read-реплик в секундах.
    /// </summary>
    [Range(1, 300)]
    public int ReplicaProbeIntervalSeconds { get; set; } = 5;

    /// <summary>
    /// Выделенная квота конкурентных fallback-чтений на primary при деградации/отставании read-реплики.
    /// </summary>
    [Range(1, 512)]
    public int MaxPrimaryFallbackConcurrency { get; set; } = 32;

    /// <summary>
    /// Время ожидания слота в квоте fallback на primary перед управляемым отказом <c>503</c> (миллисекунды).
    /// </summary>
    [Range(10, 10_000)]
    public int PrimaryFallbackWaitTimeoutMs { get; set; } = 250;

    /// <summary>
    /// Настройки версионированного шардирования PostgreSQL Read-Model по <c>tenant_id</c>.
    /// </summary>
    public CatalogReadModelShardingOptions Sharding { get; set; } = new();
}

/// <summary>
/// Версионированный реестр маршрутизации <c>tenant_id → shard_id</c> для PostgreSQL Read-Model.
/// </summary>
public sealed class CatalogReadModelShardingOptions
{
    /// <summary>
    /// Включает строгую маршрутизацию по <c>tenant_id → shard_id</c> (неизвестный tenant завершается управляемой ошибкой без fan-out).
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Монотонная версия реестра назначений шардов (для контролируемого переключения и переноса tenant).
    /// </summary>
    [Range(1, int.MaxValue)]
    public int RegistryVersion { get; set; } = 1;

    /// <summary>
    /// Явно выделенный идентификатор шарда для legacy-данных (<c>tenant_id IS NULL</c> и legacy-событий Inventory/Order).
    /// </summary>
    public string LegacyShardId { get; set; } = "legacy";

    /// <summary>
    /// Карта физических шардов: <c>shard_id → endpoints (primary / optional replica)</c>.
    /// </summary>
    public Dictionary<string, CatalogReadModelShardEndpointOptions> Shards { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Назначения tenant на шарды: <c>tenant_id → shard_id</c>.
    /// </summary>
    public Dictionary<Guid, string> TenantAssignments { get; set; } = new();
}

/// <summary>
/// Параметры подключений одного физического шарда PostgreSQL Read-Model.
/// </summary>
public sealed class CatalogReadModelShardEndpointOptions
{
    /// <summary>
    /// Строка подключения к primary шарда (проектор, дедупликация, миграции и ограниченный fallback).
    /// </summary>
    public string PrimaryConnectionString { get; set; } = string.Empty;

    /// <summary>
    /// Опциональная строка подключения к read-реплике шарда для публичного чтения.
    /// </summary>
    public string? ReadReplicaConnectionString { get; set; }

    /// <summary>
    /// Максимальный размер пула подключений на каждый endpoint шарда (если <c>null</c> — используется общий <c>MaxPoolSize</c>).
    /// </summary>
    public int? MaxPoolSize { get; set; }
}
