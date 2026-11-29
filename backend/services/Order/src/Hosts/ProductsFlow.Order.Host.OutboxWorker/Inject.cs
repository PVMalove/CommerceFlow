using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Observability.Core.Maintenance;
using ProductsFlow.Order.Messaging.Kafka;
using ProductsFlow.Order.Persistence.Postgres;
using ProductsFlow.Persistence.Postgres.Outbox;

namespace ProductsFlow.Order.Host.OutboxWorker;

/// <summary>
/// Регистрирует изолированный хост публикации outbox <c>ProductsFlow.Order.Host.OutboxWorker</c>:
/// PostgreSQL <c>IOutboxTransactionFactory</c>, каркас Apache Kafka <see cref="IOrderEventProducer"/>
/// и фоновый сервис <see cref="OrderOutboxWorker"/> без зависимостей от RabbitMQ/MassTransit и ASP.NET Core.
/// </summary>
public static class Inject
{
    /// <summary>
    /// Подключает зависимости outbox-воркера Order и валидацию <see cref="OrderOutboxWorkerOptions"/> на старте.
    /// </summary>
    /// <param name="services">Коллекция сервисов DI.</param>
    /// <param name="configuration">Корневая конфигурация хоста.</param>
    /// <param name="sectionName">Имя секции конфигурации outbox-воркера.</param>
    /// <param name="configureOptions">Опциональное программное переопределение параметров.</param>
    /// <returns>Та же коллекция сервисов для цепочки вызовов.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> или <paramref name="configuration"/> равен <c>null</c>.</exception>
    /// <exception cref="ArgumentException"><paramref name="sectionName"/> пуст или состоит из пробелов.</exception>
    public static IServiceCollection AddOrderOutboxWorker(
        this IServiceCollection services,
        IConfiguration configuration,
        string sectionName = OrderOutboxWorkerOptions.SectionName,
        Action<OrderOutboxWorkerOptions>? configureOptions = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionName);

        services.AddOrderPostgresPersistence(configuration);
        services.AddOrderKafkaMessaging(configuration);
        services.TryAddSingleton(TimeProvider.System);

        var optionsBuilder = services.AddOptions<OrderOutboxWorkerOptions>()
            .Bind(configuration.GetSection(sectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        if (configureOptions is not null)
        {
            optionsBuilder.Configure(configureOptions);
        }

        services.AddOptions<OrderIdempotencyRetentionOptions>()
            .Bind(configuration.GetSection(OrderIdempotencyRetentionOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IOutboxRetentionPruner, PostgresOutboxRetentionPruner>(provider =>
            new PostgresOutboxRetentionPruner(provider.GetRequiredService<NpgsqlDataSource>(), "order.outbox_messages")));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IOutboxRetentionPruner, PostgresOrderIdempotencyRetentionPruner>());
        services.AddOutboxRetentionCleanup(configuration);

        services.TryAddSingleton<OrderOutboxWorker>();
        services.AddHostedService(provider => provider.GetRequiredService<OrderOutboxWorker>());
        return services;
    }
}
