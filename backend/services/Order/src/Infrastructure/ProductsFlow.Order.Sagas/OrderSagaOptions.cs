namespace ProductsFlow.Order.Sagas;

/// <summary>
/// Ограничения ожидания и обработки саги заказа.
/// </summary>
public sealed class OrderSagaOptions
{
    /// <summary>
    /// Время ожидания ответа участника до компенсации или сверки.
    /// </summary>
    public TimeSpan OperationTimeout
    {
        get;
        init;
    } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Интервал проверки сохранённых таймаутов.
    /// </summary>
    public TimeSpan TimeoutPollInterval
    {
        get;
        init;
    } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Число просроченных саг, обрабатываемых за один проход.
    /// </summary>
    public int TimeoutBatchSize
    {
        get;
        init;
    } = 100;
}
