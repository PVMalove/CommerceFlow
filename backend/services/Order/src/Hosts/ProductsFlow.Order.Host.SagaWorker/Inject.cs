using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Npgsql;
using ProductsFlow.Order.Application;
using ProductsFlow.Order.Infrastructure;
using ProductsFlow.Order.Messaging.Kafka;
using ProductsFlow.Order.Persistence.Postgres;
using ProductsFlow.Order.Sagas;
using ProductsFlow.Order.Sagas.Persistence;
using ProductsFlow.Order.Sagas.Timeouts;

namespace ProductsFlow.Order.Host.SagaWorker;

/// <summary>
/// Регистрирует изолированный хост оркестратора саги <c>ProductsFlow.Order.Host.SagaWorker</c>:
/// <see cref="OrderSagaDbContext"/>, состояние и outbox MassTransit, транспорт RabbitMQ,
/// фоновый диспетчер таймаутов и Kafka-консьюмер ответов саги (<see cref="OrderKafkaSagaReplyWorker"/>).
/// DDL-миграции выполняются исключительно в <c>Host.Migrator</c>.
/// </summary>
public static class Inject
{
    /// <summary>
    /// Подключает параметры <see cref="OrderSagaWorkerOptions"/> через <see cref="IOptionsMonitor{TOptions}"/>,
    /// машину состояний саги, CQRS-обработчики саги, Kafka-консьюмер ответов и диспетчер таймаутов.
    /// </summary>
    /// <param name="services">Коллекция сервисов DI.</param>
    /// <param name="configuration">Корневая конфигурация хоста.</param>
    /// <param name="sectionName">Имя секции конфигурации воркера саги.</param>
    /// <param name="configureOptions">Опциональное программное переопределение параметров.</param>
    /// <returns>Та же коллекция сервисов для цепочки вызовов.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> или <paramref name="configuration"/> равен <c>null</c>.</exception>
    /// <exception cref="ArgumentException"><paramref name="sectionName"/> пуст или состоит из пробелов.</exception>
    public static IServiceCollection AddOrderSagaWorker(
        this IServiceCollection services,
        IConfiguration configuration,
        string sectionName = OrderSagaWorkerOptions.SectionName,
        Action<OrderSagaWorkerOptions>? configureOptions = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionName);

        services.AddLogging();
        services.TryAddSingleton(TimeProvider.System);

        var optionsBuilder = services.AddOptions<OrderSagaWorkerOptions>()
            .Bind(configuration.GetSection(sectionName))
            .ValidateDataAnnotations()
            .Validate(
                options => TryCreateConnectionStringBuilder(options.ConnectionString),
                "Некорректный формат строки подключения OrderSagaWorker:ConnectionString.")
            .Validate(
                options => options.RabbitMqAddress is { IsAbsoluteUri: true } uri
                           && uri.Scheme is "amqp" or "amqps"
                           && uri.UserInfo.Length == 0
                           && uri.Query.Length == 0
                           && uri.Fragment.Length == 0,
                "Требуется абсолютный AMQP(S)-адрес RabbitMQ без учётных данных, query и fragment.")
            .ValidateOnStart();

        if (configureOptions is not null)
        {
            optionsBuilder.Configure(configureOptions);
        }

        services.TryAddSingleton(provider =>
        {
            var options = provider.GetRequiredService<IOptionsMonitor<OrderSagaWorkerOptions>>().CurrentValue;
            return new OrderSagaOptions
            {
                OperationTimeout = TimeSpan.FromSeconds(options.OperationTimeoutSeconds),
                TimeoutPollInterval = TimeSpan.FromSeconds(options.TimeoutPollIntervalSeconds),
                TimeoutBatchSize = options.TimeoutBatchSize
            };
        });

        services.Configure<MassTransitHostOptions>(host =>
        {
            host.WaitUntilStarted = true;
            host.StartTimeout = TimeSpan.FromSeconds(30);
            host.StopTimeout = TimeSpan.FromSeconds(30);
        });

        services.AddDbContext<OrderSagaDbContext>((provider, builder) =>
        {
            var options = provider.GetRequiredService<IOptionsMonitor<OrderSagaWorkerOptions>>().CurrentValue;
            builder.UseNpgsql(
                options.ConnectionString,
                postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", "order_saga"));
        });

        services.TryAddScoped<OrderSagaTimeoutDispatcher>();

        services.AddMassTransit(registration =>
        {
            registration.SetKebabCaseEndpointNameFormatter();
            registration.AddOrderSagaStateMachine();
            registration.UsingRabbitMq((context, bus) =>
            {
                var options = context.GetRequiredService<IOptionsMonitor<OrderSagaWorkerOptions>>().CurrentValue;
                bus.Host(options.RabbitMqAddress!, host =>
                {
                    host.Username(options.RabbitMqUsername);
                    host.Password(options.RabbitMqPassword);
                });
                bus.ConfigureEndpoints(context);
            });
        });

        services.AddOrderPostgresPersistence(configuration);
        services.AddOrderPostgresRepositories();
        services.AddOrderSagaCoordinationUseCases();
        services.AddOrderKafkaMessaging(configuration);
        services.TryAddSingleton<OrderSagaKafkaReplyHandler>();
        services.TryAddSingleton<OrderKafkaSagaReplyWorker>();
        services.AddHostedService(provider => provider.GetRequiredService<OrderKafkaSagaReplyWorker>());

        services.TryAddSingleton<OrderSagaTimeoutWorker>();
        services.AddHostedService(provider => provider.GetRequiredService<OrderSagaTimeoutWorker>());
        return services;
    }

    private static bool TryCreateConnectionStringBuilder(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return false;
        }

        try
        {
            var builder = new NpgsqlConnectionStringBuilder(connectionString);
            return builder.Count > 0;
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException)
        {
            return false;
        }
    }
}
