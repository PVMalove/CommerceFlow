using System.Text.Json;
using ProductsFlow.Kernel.Platform.Outbox;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace ProductsFlow.Messaging.RabbitMq.Outbox;

// A dedicated channel with broker confirmations and confirmation tracking is mandatory.
/// <summary>
/// Транспорт событий RabbitMQ с проверкой маршрута и publisher confirms.
/// </summary>
public sealed class RabbitMqOutboxTransport : IOutboxTransport, IAsyncDisposable
{
    private readonly IChannel channel;
    private readonly Func<string, (string Exchange, string RoutingKey)>? routing;

    /// <summary>
    /// Принимает выделенный канал с включёнными publisher confirms и отслеживанием подтверждений.
    /// </summary>
    /// <param name="channel">Канал, владение которым передаётся транспорту.</param>
    /// <param name="routing">Необязательный выбор адресата для событий, требующих конкретную очередь.</param>
    public RabbitMqOutboxTransport(IChannel channel,
        Func<string, (string Exchange, string RoutingKey)>? routing = null)
    {
        this.channel = channel;
        this.routing = routing;
    }

    /// <summary>
    /// Показывает, открыт ли канал; закрытый транспорт требуется создать заново.
    /// </summary>
    public bool IsOpen => this.channel.IsOpen;

    /// <summary>
    /// Публикует событие с проверкой маршрутизации и подтверждением RabbitMQ.
    /// </summary>
    /// <param name="message">Исходящее событие либо запись outbox.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — <c>true</c> после подтверждённой отправки; <c>false</c> при неподтверждённой или немаршрутизируемой публикации.</returns>
    public async Task<bool> PublishAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        var headers = Kernel.Platform.Outbox.Outbox.DeserializeTraceContext(message.TraceContext)
            .ToDictionary(pair => pair.Key, pair => (object?)pair.Value);
        var properties = new BasicProperties
        {
            MessageId = message.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Type = message.EventType,
            ContentType = "application/json",
            DeliveryMode = DeliveryModes.Persistent,
            Timestamp = new AmqpTimestamp(message.OccurredAt.ToUnixTimeSeconds()),
            Headers = headers
        };
        try
        {
            var (exchange, key) = this.routing?.Invoke(message.EventType)
                                  ?? (Kernel.Platform.Outbox.Outbox.EventsExchange, message.EventType);
            await this.channel.BasicPublishAsync(exchange, key,
                mandatory: true, properties, JsonSerializer.SerializeToUtf8Bytes(message.Payload), cancellationToken);
            return true;
        }
        catch (RabbitMQClientException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>
    /// Освобождает принадлежащие экземпляру ресурсы.
    /// </summary>
    /// <returns>Задача <see cref="ValueTask"/>, которая завершается после выполнения операции.</returns>
    public ValueTask DisposeAsync() => this.channel.DisposeAsync();
}
