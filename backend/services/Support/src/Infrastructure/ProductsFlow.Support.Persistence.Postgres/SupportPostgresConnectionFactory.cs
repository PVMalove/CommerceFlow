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
    /// Открывает новое асинхронное подключение к схеме <c>support</c>.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Открытое подключение <see cref="NpgsqlConnection"/>.</returns>
    ValueTask<NpgsqlConnection> OpenConnectionAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Реализация <see cref="ISupportPostgresConnectionFactory"/> поверх пула <see cref="NpgsqlDataSource"/>.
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

    /// <inheritdoc />
    public ValueTask<NpgsqlConnection> OpenConnectionAsync(CancellationToken cancellationToken = default) =>
        this.dataSource.Value.OpenConnectionAsync(cancellationToken);

    /// <inheritdoc />
    public void Dispose()
    {
        if (this.dataSource.IsValueCreated)
        {
            this.dataSource.Value.Dispose();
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
}
