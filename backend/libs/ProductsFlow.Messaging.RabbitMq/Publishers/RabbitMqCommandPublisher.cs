using System.Diagnostics;
using ProductsFlow.Kernel.Platform.Messaging;
using ProductsFlow.Kernel.Platform.Outbox;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace ProductsFlow.Messaging.RabbitMq.Publishers;

/// <summary>
/// Транспорт команд RabbitMQ с проверкой маршрута и publisher confirms.
/// </summary>
public sealed class RabbitMqCommandPublisher : ICommandPublisher, IAsyncDisposable
{
    private readonly IChannel channel;

    private RabbitMqCommandPublisher(IChannel channel) => this.channel = channel;

    /// <summary>
    /// Создаёт запись после проверки доменных правил.
    /// </summary>
    /// <param name="connection">Открытое подключение; вызывающая сторона управляет его временем жизни.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — готовый транспорт с publisher confirms; освобождение остаётся обязанностью вызывающей стороны.</returns>
    public static async Task<RabbitMqCommandPublisher> CreateAsync(IConnection connection,
        CancellationToken cancellationToken = default)
    {
        var options = new CreateChannelOptions(publisherConfirmationsEnabled: true,
            publisherConfirmationTrackingEnabled: true);
        return new(await connection.CreateChannelAsync(options, cancellationToken));
    }

    /// <summary>
    /// Публикует команду с проверкой маршрутизации и подтверждением RabbitMQ.
    /// </summary>
    /// <param name="command">Конверт команды с ключами корреляции и дедупликации.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача <see cref="Task{TResult}"/>, результат которой — <c>true</c> после подтверждённой отправки; <c>false</c> при неподтверждённой или немаршрутизируемой публикации.</returns>
    public async Task<bool> PublishAsync(CommandEnvelope command, CancellationToken cancellationToken = default)
    {
        var headers = new Dictionary<string, object?>();
        var activity = Activity.Current;
        if (activity?.IdFormat == ActivityIdFormat.W3C && activity.Id is { } traceparent)
        {
            headers["traceparent"] = traceparent;
            if (activity.TraceStateString is { } tracestate) headers["tracestate"] = tracestate;
        }

        var properties = new BasicProperties
        {
            MessageId = command.CommandId.ToString(),
            Type = command.CommandType,
            ContentType = "application/json",
            DeliveryMode = DeliveryModes.Persistent,
            Headers = headers
        };
        try
        {
            await channel.BasicPublishAsync(ProductsFlow.Kernel.Platform.Outbox.Outbox.CommandsExchange,
                command.CommandType, mandatory: true, properties, command.Serialize(), cancellationToken);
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
    public ValueTask DisposeAsync() => channel.DisposeAsync();
}
