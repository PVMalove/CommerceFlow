namespace ProductsFlow.Kernel.Platform.Messaging;

/// <summary>
/// Операции объявления обменников, очередей и связей брокера.
/// </summary>
public interface ITopologyChannel
{
    /// <summary>
    /// Объявляет обменник указанного типа и режима сохранения.
    /// </summary>
    /// <param name="name">Имя ресурса брокера.</param>
    /// <param name="kind">Тип маршрутизации обменника.</param>
    /// <param name="durable">Сохранение объявления после перезапуска брокера.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача, завершающаяся после выполнения операции.</returns>
    Task DeclareExchangeAsync(string name, ExchangeKind kind, bool durable, CancellationToken cancellationToken);

    /// <summary>
    /// Объявляет очередь с настройками хранения, задержек и маршрутизации.
    /// </summary>
    /// <param name="name">Имя ресурса брокера.</param>
    /// <param name="durable">Сохранение объявления после перезапуска брокера.</param>
    /// <param name="arguments">Аргументы очереди: TTL в миллисекундах и параметры маршрутизации; <c>null</c> означает отсутствие значения.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача, завершающаяся после выполнения операции.</returns>
    Task DeclareQueueAsync(string name, bool durable, IReadOnlyDictionary<string, object?> arguments,
        CancellationToken cancellationToken);

    /// <summary>
    /// Связывает очередь с обменником и ключом маршрутизации.
    /// </summary>
    /// <param name="queue">Имя очереди для объявления или привязки.</param>
    /// <param name="exchange">Имя обменника сообщений.</param>
    /// <param name="routingKey">Ключ маршрутизации сообщения.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача, завершающаяся после выполнения операции.</returns>
    Task BindQueueAsync(string queue, string exchange, string routingKey, CancellationToken cancellationToken);
}
