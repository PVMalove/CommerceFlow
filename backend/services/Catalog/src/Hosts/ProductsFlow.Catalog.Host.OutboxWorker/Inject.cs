using Microsoft.Extensions.Options;
using Npgsql;
using ProductsFlow.Catalog.Infrastructure;
using ProductsFlow.Catalog.Persistence.SqlServer;
using ProductsFlow.Kernel.Platform.Outbox;
using ProductsFlow.Messaging.RabbitMq;
using ProductsFlow.Observability.Core.Maintenance;
using ProductsFlow.Persistence.Postgres.Outbox;
using ProductsFlow.Persistence.SqlServer.Configuration;
using ProductsFlow.Persistence.SqlServer.Outbox;
using RabbitMQ.Client;

namespace ProductsFlow.Catalog.OutboxWorker;

/// <summary>
/// Регистрирует отдельный процесс публикации Outbox Catalog с Publisher Confirms в RabbitMQ.
/// </summary>
public static class Inject
{
    /// <summary>
    /// Подключает целевой адаптер <b>MS SQL Server</b> (<c>SqlServerOutboxTransactionFactory</c> с <c>WITH (UPDLOCK, READPAST, ROWLOCK)</c>)
    /// и фоновую публикацию Outbox в RabbitMQ.
    /// </summary>
    /// <param name="services">Контейнер приложения.</param>
    /// <param name="configure">Настройки брокера, пакетов и задержек.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddCatalogSqlServerOutboxWorker(
        this IServiceCollection services,
        Action<CatalogOutboxOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        services.AddCatalogSqlServerPersistence()
            .AddRabbitMqEventConsumers()
            .AddRabbitMqOutboxTransport();
        services.AddSingleton<IOutboxRetentionPruner>(provider =>
        {
            var catalogOptions = provider.GetRequiredService<IOptionsMonitor<CatalogSqlServerOptions>>().CurrentValue;
            var persistenceOptions = provider.GetService<IOptionsMonitor<SqlServerPersistenceOptions>>();
            return new SqlServerOutboxRetentionPruner(catalogOptions.ConnectionString, persistenceOptions);
        });
        services.AddOutboxRetentionCleanup();

        return services.AddOutboxWorkerCore(configure);
    }

    /// <summary>
    /// Подключает переходный контекст PostgreSQL, транзакционный outbox и фоновую публикацию через RabbitMQ
    /// (сохранён для совместимости с существующими интеграционными тестами).
    /// </summary>
    /// <param name="services">Контейнер приложения.</param>
    /// <param name="connectionString">Подключение отдельной базы Catalog, исключённое из журналов.</param>
    /// <param name="configure">Настройки брокера, пакетов и задержек.</param>
    /// <returns>Та же коллекция сервисов.</returns>
    public static IServiceCollection AddCatalogOutboxWorker(
        this IServiceCollection services,
        string connectionString,
        Action<CatalogOutboxOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentNullException.ThrowIfNull(configure);

        services.AddCatalogInfrastructure(connectionString)
            .AddRabbitMqEventConsumers()
            .AddRabbitMqOutboxTransport();
        services.AddSingleton(_ => NpgsqlDataSource.Create(connectionString));
        services.AddSingleton<IOutboxTransactionFactory, PostgresOutboxFactory>();
        services.AddSingleton<IOutboxRetentionPruner>(provider =>
            new PostgresOutboxRetentionPruner(provider.GetRequiredService<NpgsqlDataSource>(), "catalog.outbox_messages"));
        services.AddOutboxRetentionCleanup();

        return services.AddOutboxWorkerCore(configure);
    }

    private static IServiceCollection AddOutboxWorkerCore(
        this IServiceCollection services,
        Action<CatalogOutboxOptions> configure)
    {
        services.AddOptions<CatalogOutboxOptions>()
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
            .Validate(value => value.ParallelPublishers is >= 1 and <= 16,
                "Parallel publishers must be between 1 and 16.")
            .Validate(value => value.BatchSize is >= 1 and <= 1000, "Batch size must be between 1 and 1000.")
            .Validate(
                value => value.PublishTimeout > TimeSpan.Zero && value.PublishTimeout.TotalMilliseconds <= int.MaxValue,
                "Publish timeout must be positive and finite.")
            .Validate(
                value => value.PollInterval > TimeSpan.Zero && value.PollInterval.TotalMilliseconds <= int.MaxValue,
                "Poll interval must be positive and finite.")
            .Validate(
                value => value.ReconnectDelay > TimeSpan.Zero && value.ReconnectDelay.TotalMilliseconds <= int.MaxValue,
                "Reconnect delay must be positive and finite.")
            .ValidateOnStart();

        services.AddSingleton<IConnectionFactory>(provider =>
        {
            var configuration = provider.GetRequiredService<IOptionsMonitor<CatalogOutboxOptions>>().CurrentValue;
            return new ConnectionFactory
            {
                Uri = configuration.Address!,
                UserName = configuration.Username,
                Password = configuration.Password,
                AutomaticRecoveryEnabled = false,
                RequestedConnectionTimeout = TimeSpan.FromSeconds(10),
                ContinuationTimeout = TimeSpan.FromSeconds(10)
            };
        });

        services.AddSingleton<OutboxMetrics>();
        services.AddSingleton<CatalogOutboxPublisherFactory>();
        services.AddSingleton<CatalogOutboxWorker>();
        services.AddHostedService(provider => provider.GetRequiredService<CatalogOutboxWorker>());
        return services;
    }
}
