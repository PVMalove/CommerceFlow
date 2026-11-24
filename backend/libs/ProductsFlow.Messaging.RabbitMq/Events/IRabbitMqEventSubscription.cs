namespace ProductsFlow.Messaging.RabbitMq.Events;

/// <summary>
/// Управляет временем жизни подписки, каналами и незавершёнными доставками.
/// </summary>
public interface IRabbitMqEventSubscription : IAsyncDisposable
{
    /// <summary>
    /// Завершается при закрытии канала или сбое транспорта; владелец должен освободить подписку и восстановить подключение.
    /// </summary>
    Task Completion
    {
        get;
    }
}
