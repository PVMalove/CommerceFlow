using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace ProductsFlow.Identity.Infrastructure.Profile;

/// <summary>
/// Фоновый подписчик PostgreSQL <c>LISTEN identity_profile_cache_invalidation</c>,
/// синхронно сбрасывающий локальный кэш <see cref="CachedIdentityProfileReader"/> на всех репликах <c>identity-api</c>
/// при блокировке или реактивации пользователя на любом другом поде.
/// </summary>
/// <param name="dataSource">Пул подключений primary PostgreSQL Identity.</param>
/// <param name="cache">Локальный кэш профилей текущего пода.</param>
/// <param name="logger">Структурированный журнал подписчика.</param>
public sealed class PostgresIdentityProfileInvalidationListener(
    NpgsqlDataSource dataSource,
    CachedIdentityProfileReader cache,
    ILogger<PostgresIdentityProfileInvalidationListener> logger) : BackgroundService
{
    /// <summary>
    /// Разбирает полезную нагрузку уведомления <c>NOTIFY</c> и сбрасывает локальную запись кэша.
    /// </summary>
    /// <param name="payload">Строковый UUID пользователя из PostgreSQL <c>NOTIFY</c>.</param>
    /// <returns><c>true</c>, если UUID распознан и применён к локальному кэшу.</returns>
    public bool ApplyNotificationPayload(string? payload)
    {
        if (!Guid.TryParse(payload, out var userId) || userId == Guid.Empty)
        {
            return false;
        }

        cache.InvalidateLocal(userId);
        return true;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var backoffSeconds = 1;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var connection = await dataSource.OpenConnectionAsync(stoppingToken);
                connection.Notification += (_, args) => ApplyNotificationPayload(args.Payload);

                await using (var listen = new NpgsqlCommand(
                    $"LISTEN {PostgresIdentityProfileInvalidationPublisher.ChannelName}",
                    connection))
                {
                    await listen.ExecuteNonQueryAsync(stoppingToken);
                }

                backoffSeconds = 1;
                while (!stoppingToken.IsCancellationRequested)
                {
                    await connection.WaitAsync(stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogWarning(
                    exception,
                    "PostgreSQL profile cache invalidation listener disconnected; retrying in {DelaySeconds}s.",
                    backoffSeconds);

                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(backoffSeconds), stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }

                backoffSeconds = Math.Min(backoffSeconds * 2, 30);
            }
        }
    }
}
