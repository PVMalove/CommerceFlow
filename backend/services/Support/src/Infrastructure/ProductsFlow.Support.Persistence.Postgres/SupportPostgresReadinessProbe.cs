using Microsoft.Extensions.Options;
using Npgsql;

namespace ProductsFlow.Support.Persistence.Postgres;

/// <summary>
/// Сетевой зонд готовности PostgreSQL Support (выполняет лёгкий <c>SELECT 1</c> для <c>/health/ready</c>).
/// </summary>
public interface ISupportPostgresReadinessProbe
{
    /// <summary>
    /// Проверяет доступность PostgreSQL в пределах таймаута операции.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns><c>true</c>, если БД отвечает; иначе <c>false</c>.</returns>
    Task<bool> CheckAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Реализация сетевого зонда PostgreSQL Support поверх <see cref="NpgsqlConnection"/>.
/// </summary>
/// <param name="options">Параметры подключения PostgreSQL Support.</param>
public sealed class NpgsqlSupportPostgresReadinessProbe(IOptions<SupportPostgresOptions> options)
    : ISupportPostgresReadinessProbe
{
    /// <inheritdoc />
    public async Task<bool> CheckAsync(CancellationToken cancellationToken = default)
    {
        var connectionString = options.Value.BuildEffectiveConnectionString();
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand("SELECT 1;", connection);
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result is int value && value == 1;
    }
}
