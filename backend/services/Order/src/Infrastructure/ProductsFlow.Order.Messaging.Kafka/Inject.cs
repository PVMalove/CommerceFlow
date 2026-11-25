using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ProductsFlow.Order.Messaging.Kafka;

/// <summary>
/// Регистрирует структурный каркас адаптера Apache Kafka для микросервиса Order
/// с валидацией параметров через <see cref="Microsoft.Extensions.Options.IOptionsMonitor{TOptions}"/>.
/// </summary>
public static class Inject
{
    /// <summary>
    /// Подключает параметры топиков и заглушку продюсера Kafka для Шага 0 без запуска реального брокера.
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
            .ValidateOnStart();

        if (configureOptions is not null)
        {
            optionsBuilder.Configure(configureOptions);
        }

        services.TryAddSingleton<IOrderEventProducer, PlaceholderOrderEventProducer>();
        return services;
    }
}
