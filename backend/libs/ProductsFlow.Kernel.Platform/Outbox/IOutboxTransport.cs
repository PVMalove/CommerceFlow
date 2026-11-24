namespace ProductsFlow.Kernel.Platform.Outbox;

/// <summary>
/// Транспорт исходящих событий с подтверждением доставки брокеру.
/// </summary>
public interface IOutboxTransport
{
    // True only for a positive publisher confirmation; the adapter must use mandatory routing.
    /// <summary>
    /// Публикует событие outbox и ожидает подтверждение транспорта.
    /// </summary>
    /// <param name="message">Исходящее событие либо запись outbox.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns><c>true</c> после подтверждённой отправки; <c>false</c> при неподтверждённой или немаршрутизируемой публикации.</returns>
    Task<bool> PublishAsync(OutboxMessage message, CancellationToken cancellationToken);
}
