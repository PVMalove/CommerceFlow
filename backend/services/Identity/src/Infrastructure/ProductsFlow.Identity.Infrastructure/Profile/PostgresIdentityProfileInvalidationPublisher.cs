using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace ProductsFlow.Identity.Infrastructure.Profile;

/// <summary>
/// Неблокирующий fail-open издатель межподовых уведомлений инвалидации кэша профилей
/// через PostgreSQL <c>pg_notify</c> на канал <see cref="ChannelName"/>.
/// </summary>
/// <param name="dataSource">Пул подключений primary PostgreSQL Identity.</param>
/// <param name="logger">Структурированный журнал издателя.</param>
public sealed class PostgresIdentityProfileInvalidationPublisher(
    NpgsqlDataSource dataSource,
    ILogger<PostgresIdentityProfileInvalidationPublisher> logger)
    : BackgroundService, IIdentityProfileInvalidationPublisher
{
    /// <summary>
    /// Имя PostgreSQL-канала <c>LISTEN/NOTIFY</c> для межподовой инвалидации кэша профилей.
    /// </summary>
    public const string ChannelName = "identity_profile_cache_invalidation";

    private readonly Channel<Guid> queue = Channel.CreateBounded<Guid>(
        new BoundedChannelOptions(1024)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest
        });

    /// <inheritdoc />
    public void PublishInvalidation(Guid userId)
    {
        if (userId == Guid.Empty)
        {
            return;
        }

        this.queue.Writer.TryWrite(userId);
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var userId in this.queue.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                await using var command = dataSource.CreateCommand(
                    "SELECT pg_notify(@channel, @payload)");
                command.Parameters.AddWithValue("channel", ChannelName);
                command.Parameters.AddWithValue("payload", userId.ToString("D"));
                await command.ExecuteNonQueryAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogWarning(
                    exception,
                    "Failed to broadcast profile cache invalidation via PostgreSQL NOTIFY for user {UserId}; falling back to TTL.",
                    userId);
            }
        }
    }
}
