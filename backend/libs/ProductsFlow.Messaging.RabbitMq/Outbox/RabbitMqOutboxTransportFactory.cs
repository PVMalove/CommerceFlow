using Microsoft.Extensions.DependencyInjection;
using RabbitMQ.Client;

namespace ProductsFlow.Messaging.RabbitMq.Outbox;

/// <summary>
/// Создаёт через DI транспорт outbox с отдельным каналом подтверждаемой публикации.
/// </summary>
/// <param name="services">Контейнер зависимостей транспорта.</param>
public sealed class RabbitMqOutboxTransportFactory(IServiceProvider services)
{
    /// <summary>
    /// Открывает канал с publisher confirms и передаёт его транспорту.
    /// </summary>
    /// <param name="connection">Подключение, принадлежащее вызывающей стороне.</param>
    /// <param name="cancellationToken">Токен отмены открытия канала.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой содержит транспорт, требующий освобождения после использования.</returns>
    public Task<RabbitMqOutboxTransport> CreateAsync(IConnection connection,
        CancellationToken cancellationToken = default) =>
        CreateWithRoutingAsync(connection, null, cancellationToken);

    /// <summary>Открывает транспорт с явной адресацией выбранных сообщений.</summary>
    public async Task<RabbitMqOutboxTransport> CreateWithRoutingAsync(IConnection connection,
        Func<string, (string Exchange, string RoutingKey)>? routing, CancellationToken cancellationToken = default)
    {
        var channel = await connection.CreateChannelAsync(new CreateChannelOptions(
            publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true), cancellationToken);
        try
        {
            return routing is null
                ? ActivatorUtilities.CreateInstance<RabbitMqOutboxTransport>(services, channel)
                : new RabbitMqOutboxTransport(channel, routing);
        }
        catch
        {
            await channel.DisposeAsync();
            throw;
        }
    }
}
