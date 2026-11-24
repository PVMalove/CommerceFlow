namespace ProductsFlow.Kernel.Platform.Messaging;

/// <summary>
/// Надёжная перепубликация неуспешной доставки в очередь повтора.
/// </summary>
public interface IRetryPublisher
{
    // True means the retry message was confirmed and routed by the broker.
    /// <summary>
    /// Перепубликует исходную доставку в очередь следующего этапа и ожидает подтверждение.
    /// </summary>
    /// <param name="delivery">Исходная доставка с историей повторов.</param>
    /// <param name="queueName">Имя очереди назначения.</param>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns><c>true</c> после подтверждённой отправки; <c>false</c> при неподтверждённой или немаршрутизируемой публикации.</returns>
    Task<bool> PublishAsync(IIncomingDelivery delivery, string queueName, CancellationToken cancellationToken);
}
