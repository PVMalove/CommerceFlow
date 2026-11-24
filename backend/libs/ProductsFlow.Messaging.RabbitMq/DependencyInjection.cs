using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ProductsFlow.Messaging.RabbitMq.Events;
using ProductsFlow.Messaging.RabbitMq.Outbox;

namespace ProductsFlow.Messaging.RabbitMq;

/// <summary>
/// Регистрирует экземпляры сервисов потребления событий RabbitMQ.
/// </summary>
public static class DependencyInjection
{
    /// <summary>
    /// Подключает фабрику подписок и принадлежащий контейнеру источник трассировки.
    /// </summary>
    /// <param name="services">Контейнер приложения.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddRabbitMqEventConsumers(this IServiceCollection services)
    {
        services.AddLogging();
        services.TryAddSingleton<RabbitMqEventTracing>();
        services.TryAddSingleton<RabbitMqEventConsumerFactory>();
        return services;
    }

    /// <summary>
    /// Подключает фабрику выделенных каналов outbox с подтверждениями публикации.
    /// </summary>
    /// <param name="services">Контейнер приложения.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddRabbitMqOutboxTransport(this IServiceCollection services)
    {
        services.TryAddSingleton<RabbitMqOutboxTransportFactory>();
        return services;
    }
}
