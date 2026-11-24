namespace ProductsFlow.Kernel.Platform.Messaging;

/// <summary>
/// Подтверждение и отклонение доставки без привязки к конкретному брокеру.
/// </summary>
public interface IIncomingDelivery
{
    /// <summary>
    /// Имена очередей из заголовка x-death для определения следующего этапа повтора.
    /// </summary>
    IReadOnlyList<string?> DeathQueueNames
    {
        get;
    }

    /// <summary>
    /// Подтверждает доставку после успешной обработки или подтверждённой публикации повтора.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача, завершающаяся после выполнения операции.</returns>
    Task AckAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Отклоняет доставку без возврата в исходную очередь, позволяя брокеру применить dead-letter-маршрут.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены асинхронной операции.</param>
    /// <returns>Задача, завершающаяся после выполнения операции.</returns>
    Task RejectWithoutRequeueAsync(CancellationToken cancellationToken);
}
