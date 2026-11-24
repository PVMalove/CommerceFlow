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
    public async Task<RabbitMqOutboxTransport> CreateAsync(IConnection connection,
        CancellationToken cancellationToken = default)
    {
        var channel = await connection.CreateChannelAsync(new CreateChannelOptions(
            publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true), cancellationToken);
        try
        {
            return ActivatorUtilities.CreateInstance<RabbitMqOutboxTransport>(services, channel);
        }
        catch
        {
            await channel.DisposeAsync();
            throw;
        }
    }
}
