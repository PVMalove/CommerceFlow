using System.Text;
using Microsoft.Extensions.Options;
using ProductsFlow.Catalog.Application;
using ProductsFlow.Catalog.Infrastructure;
using ProductsFlow.Catalog.Persistence.SqlServer;
using ProductsFlow.Messaging.RabbitMq;
using ProductsFlow.Kernel.Platform.Messaging;
using RabbitMQ.Client;

namespace ProductsFlow.Catalog.Worker;

/// <summary>
/// Регистрирует worker проекции владельцев без HTTP-клиента Identity и без автоматических миграций.
/// </summary>
public static class Inject
{
    /// <summary>
    /// Подключает целевой адаптер <b>MS SQL Server</b>, CQRS-обработчик проекции владельца и управляемое восстановление RabbitMQ.
    /// </summary>
    /// <param name="services">Контейнер host.</param>
    /// <param name="configure">Параметры брокера, очередей повторов и задержки восстановления.</param>
    /// <returns>Та же коллекция для последующей регистрации.</returns>
    public static IServiceCollection AddCatalogSqlServerOwnerWorker(
        this IServiceCollection services,
        Action<CatalogWorkerOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        services.AddCatalogSqlServerPersistence()
            .AddCatalogOwnerProjection()
            .AddRabbitMqEventConsumers();

        return services.AddOwnerWorkerCore(configure);
    }

    /// <summary>
    /// Подключает переходный адаптер PostgreSQL, обработчик событий, топологию и управляемое восстановление RabbitMQ
    /// (сохранён для совместимости с существующими интеграционными тестами).
    /// </summary>
    /// <param name="services">Контейнер host.</param>
    /// <param name="connectionString">Подключение базы Catalog.</param>
    /// <param name="configure">Параметры брокера, очередей повторов и задержки восстановления.</param>
    /// <returns>Та же коллекция для последующей регистрации.</returns>
    public static IServiceCollection AddCatalogProjectionWorker(
        this IServiceCollection services,
        string connectionString,
        Action<CatalogWorkerOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentNullException.ThrowIfNull(configure);

        services.AddCatalogInfrastructure(connectionString)
            .AddCatalogOwnerProjection()
            .AddRabbitMqEventConsumers();

        return services.AddOwnerWorkerCore(configure);
    }

    private static IServiceCollection AddOwnerWorkerCore(
        this IServiceCollection services,
        Action<CatalogWorkerOptions> configure)
    {
        services.AddOptions<CatalogWorkerOptions>()
            .Configure(configure)
            .Validate(
                value => value.Address is { IsAbsoluteUri: true } uri
                         && uri.Scheme is "amqp" or "amqps"
                         && uri.UserInfo.Length == 0
                         && uri.Query.Length == 0
                         && uri.Fragment.Length == 0,
                "An AMQP(S) broker address without credentials is required.")
            .Validate(
                value => !string.IsNullOrWhiteSpace(value.Username) && !string.IsNullOrEmpty(value.Password),
                "RabbitMQ credentials are required.")
            .Validate(
                value => !string.IsNullOrWhiteSpace(value.QueueName)
                         && Encoding.UTF8.GetByteCount(value.QueueName) <= 180
                         && value.RetryStages.Count > 0
                         && value.RetryStages.All(stage =>
                             !string.IsNullOrWhiteSpace(stage.Key)
                             && stage.Value > 0
                             && Encoding.UTF8.GetByteCount($"{value.QueueName}.{stage.Key}") <= 255),
                "A queue name and ordered positive retry TTL values are required.")
            .Validate(
                value => value.ReconnectDelay > TimeSpan.Zero && value.ReconnectDelay.TotalMilliseconds <= int.MaxValue,
                "Reconnect delay must be positive and finite.")
            .ValidateOnStart();

        services.AddSingleton<IConnectionFactory>(provider =>
        {
            var configuration = provider.GetRequiredService<IOptionsMonitor<CatalogWorkerOptions>>().CurrentValue;
            return new ConnectionFactory
            {
                Uri = configuration.Address!,
                UserName = configuration.Username,
                Password = configuration.Password,
                AutomaticRecoveryEnabled = false,
                ConsumerDispatchConcurrency = 1,
                RequestedConnectionTimeout = TimeSpan.FromSeconds(10),
                ContinuationTimeout = TimeSpan.FromSeconds(10)
            };
        });

        services.AddSingleton(provider =>
        {
            var key = provider.GetRequiredService<IOptions<CatalogWorkerOptions>>().Value.DeactivationProofKey;
            return string.IsNullOrEmpty(key) ? null! : new OwnerBarrierProof(key);
        });

        services.AddSingleton<CatalogOwnerProjectionWorker>();
        services.AddHostedService(provider => provider.GetRequiredService<CatalogOwnerProjectionWorker>());
        return services;
    }
}
