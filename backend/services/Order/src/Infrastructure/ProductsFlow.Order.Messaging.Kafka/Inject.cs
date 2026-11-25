using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ProductsFlow.Kernel.Platform.Outbox;

namespace ProductsFlow.Order.Messaging.Kafka;

/// <summary>
/// Регистрирует продакшен-адаптер Apache Kafka (<c>Confluent.Kafka</c>) для микросервиса Order
/// с валидацией параметров на старте, идемпотентным продюсером, транспортом outbox и DLQ-процессором.
/// </summary>
public static class Inject
{
    /// <summary>
    /// Подключает параметры топиков, метрики, идемпотентный <see cref="ConfluentOrderEventProducer"/>,
    /// <see cref="OrderKafkaOutboxTransport"/> (<see cref="IOutboxTransport"/>) и <see cref="OrderKafkaReplyProcessor"/>.
    /// </summary>
    /// <param name="services">Контейнер зависимостей приложения.</param>
    /// <param name="configuration">Корневая конфигурация хоста для привязки секции Kafka.</param>
    /// <param name="sectionName">Имя секции конфигурации Kafka.</param>
    /// <param name="configureOptions">Опциональное программное переопределение параметров Kafka.</param>
    /// <returns>Та же коллекция сервисов для продолжения регистрации.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> или <paramref name="configuration"/> равен <c>null</c>.</exception>
    /// <exception cref="ArgumentException"><paramref name="sectionName"/> пуст или состоит из пробелов.</exception>
    public static IServiceCollection AddOrderKafkaMessaging(
        this IServiceCollection services,
        IConfiguration configuration,
        string sectionName = OrderKafkaOptions.SectionName,
        Action<OrderKafkaOptions>? configureOptions = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionName);

        services.AddLogging();

        var optionsBuilder = services.AddOptions<OrderKafkaOptions>()
            .Bind(configuration.GetSection(sectionName))
            .ValidateDataAnnotations()
            .Validate(
                options => !string.IsNullOrWhiteSpace(options.BootstrapServers),
                "OrderKafka:BootstrapServers must contain at least one broker host:port.")
            .ValidateOnStart();

        if (configureOptions is not null)
        {
            optionsBuilder.Configure(configureOptions);
        }

        services.TryAddSingleton<OrderKafkaMetrics>();
        services.TryAddSingleton<IOrderEventProducer, ConfluentOrderEventProducer>();
        services.TryAddSingleton<IOutboxTransport, OrderKafkaOutboxTransport>();
        services.TryAddSingleton<OrderKafkaReplyProcessor>();
        return services;
    }
}
