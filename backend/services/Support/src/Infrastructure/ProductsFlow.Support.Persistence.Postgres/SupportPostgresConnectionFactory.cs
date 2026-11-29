using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace ProductsFlow.Support.Persistence.Postgres;

/// <summary>
/// Фабрика открытых подключений PostgreSQL Support с фиксированным <c>SearchPath = "support,public"</c>.
/// </summary>
public interface ISupportPostgresConnectionFactory
{
    /// <summary>
    /// <c>true</c>, если настроена выделенная read-replica PostgreSQL для read-only запросов.
    /// </summary>
    bool UsesDedicatedReadReplica { get; }

    /// <summary>
    /// Открывает новое асинхронное подключение к primary схеме <c>support</c>.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Открытое подключение <see cref="NpgsqlConnection"/>.</returns>
    ValueTask<NpgsqlConnection> OpenConnectionAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Открывает новое асинхронное подключение к read-replica схемы <c>support</c> (или fallback на primary).
    /// </summary>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Открытое подключение <see cref="NpgsqlConnection"/>.</returns>
    ValueTask<NpgsqlConnection> OpenReadOnlyConnectionAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Реализация <see cref="ISupportPostgresConnectionFactory"/> поверх пула <see cref="NpgsqlDataSource"/>
/// с опциональной маршрутизацией read-only запросов на read-replica.
/// </summary>
/// <param name="options">Параметры PostgreSQL Support.</param>
/// <param name="logger">Структурированный журнал адаптера PostgreSQL.</param>
public sealed class NpgsqlSupportPostgresConnectionFactory(
    IOptions<SupportPostgresOptions> options,
    ILogger<NpgsqlSupportPostgresConnectionFactory> logger) : ISupportPostgresConnectionFactory, IDisposable
{
    private readonly Lazy<NpgsqlDataSource> dataSource = new(() =>
    {
        var effective = options.Value.BuildEffectiveConnectionString();
        SupportPostgresLog.DataSourceInitialized(logger);
        return NpgsqlDataSource.Create(effective);
    });

    private readonly Lazy<NpgsqlDataSource> readOnlyDataSource = new(() =>
    {
        var effective = options.Value.BuildEffectiveReadOnlyConnectionString();
        SupportPostgresLog.ReadReplicaDataSourceInitialized(logger);
        return NpgsqlDataSource.Create(effective);
    });

    /// <inheritdoc />
    public bool UsesDedicatedReadReplica => options.Value.HasDedicatedReadReplica;

    /// <inheritdoc />
    public ValueTask<NpgsqlConnection> OpenConnectionAsync(CancellationToken cancellationToken = default) =>
        this.dataSource.Value.OpenConnectionAsync(cancellationToken);

    /// <inheritdoc />
    public ValueTask<NpgsqlConnection> OpenReadOnlyConnectionAsync(CancellationToken cancellationToken = default) =>
        UsesDedicatedReadReplica
            ? this.readOnlyDataSource.Value.OpenConnectionAsync(cancellationToken)
            : this.dataSource.Value.OpenConnectionAsync(cancellationToken);

    /// <inheritdoc />
    public void Dispose()
    {
        if (this.dataSource.IsValueCreated)
        {
            this.dataSource.Value.Dispose();
        }

        if (this.readOnlyDataSource.IsValueCreated)
        {
            this.readOnlyDataSource.Value.Dispose();
        }
    }
}

/// <summary>
/// Структурированные журналы адаптера PostgreSQL Support через <c>[LoggerMessage]</c>.
/// </summary>
internal static partial class SupportPostgresLog
{
    [LoggerMessage(EventId = 7341, Level = LogLevel.Information, Message = "Initialized Support PostgreSQL NpgsqlDataSource with SearchPath=support,public")]
    internal static partial void DataSourceInitialized(ILogger logger);

    [LoggerMessage(EventId = 7342, Level = LogLevel.Information, Message = "Initialized Support PostgreSQL read-replica NpgsqlDataSource with SearchPath=support,public")]
    internal static partial void ReadReplicaDataSourceInitialized(ILogger logger);
}
