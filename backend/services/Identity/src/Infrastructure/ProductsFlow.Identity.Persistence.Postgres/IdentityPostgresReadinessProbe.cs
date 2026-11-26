using Npgsql;

namespace ProductsFlow.Identity.Persistence.Postgres;

/// <summary>
/// Проверка доступности PostgreSQL микросервиса Identity для readiness-зонда <c>/health/ready</c>.
/// </summary>
/// <param name="dataSource">Пул подключений PostgreSQL Identity.</param>
public sealed class IdentityPostgresReadinessProbe(NpgsqlDataSource dataSource)
{
    /// <summary>
    /// Выполняет лёгкий запрос <c>SELECT 1</c> с ограничением по времени 2 секунды для подтверждения доступности БД.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены проверки.</param>
    /// <returns><c>true</c>, если PostgreSQL отвечает; иначе <c>false</c>.</returns>
    public async Task<bool> CheckAsync(CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        await using var command = dataSource.CreateCommand("SELECT 1");
        command.CommandTimeout = 2;
        _ = await command.ExecuteScalarAsync(timeout.Token);
        return true;
    }
}
