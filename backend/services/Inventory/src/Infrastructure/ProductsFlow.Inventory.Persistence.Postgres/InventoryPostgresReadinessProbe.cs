using Microsoft.Extensions.Options;
using Npgsql;

namespace ProductsFlow.Inventory.Persistence.Postgres;

/// <summary>
/// Проверка доступности PostgreSQL Write DB микросервиса Inventory для readiness-зонда <c>/health/ready</c>.
/// </summary>
/// <param name="optionsMonitor">Монитор параметров подключения PostgreSQL.</param>
public sealed class InventoryPostgresReadinessProbe(IOptionsMonitor<InventoryPostgresOptions> optionsMonitor)
{
    /// <summary>
    /// Выполняет лёгкий запрос <c>SELECT 1</c> для подтверждения доступности базы данных.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены проверки.</param>
    /// <returns><c>true</c>, если PostgreSQL отвечает; иначе <c>false</c>.</returns>
    public async Task<bool> CheckAsync(CancellationToken cancellationToken = default)
    {
        var connectionString = optionsMonitor.CurrentValue.BuildEffectiveConnectionString();
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand("SELECT 1", connection);
        _ = await command.ExecuteScalarAsync(cancellationToken);
        return true;
    }
}
