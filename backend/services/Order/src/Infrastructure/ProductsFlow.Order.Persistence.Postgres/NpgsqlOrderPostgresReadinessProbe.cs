using Microsoft.Extensions.Logging;
using Npgsql;

namespace ProductsFlow.Order.Persistence.Postgres;

/// <summary>
/// Проверяет готовность PostgreSQL через <see cref="NpgsqlDataSource"/>.
/// </summary>
/// <param name="dataSource">Пул подключений PostgreSQL микросервиса Order.</param>
/// <param name="logger">Журнал диагностических предупреждений без раскрытия секретов подключения.</param>
internal sealed class NpgsqlOrderPostgresReadinessProbe(
    NpgsqlDataSource dataSource,
    ILogger<NpgsqlOrderPostgresReadinessProbe> logger) : IOrderPostgresReadinessProbe
{
    /// <inheritdoc />
    public async Task<bool> IsReadyAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await using var command = dataSource.CreateCommand("SELECT 1");
            _ = await command.ExecuteScalarAsync(cancellationToken);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException)
        {
            logger.LogWarning(exception, "Order PostgreSQL readiness probe failed.");
            return false;
        }
    }
}
